
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using LLama;
using LLama.Common;
using LLama.Native;
using LLama.Sampling;

namespace ClientPlugin
{
    public partial class Plugin
    {
        private LLamaWeights _llamaModel;
        private ModelParams _modelParams;
        private readonly object _inferenceLock = new object();

        private const uint ContextSize = 4096;

        [DllImport("libc", SetLastError = true)]
        private static extern int unsetenv(string name);

        [DllImport("libc", SetLastError = true, CharSet = CharSet.Ansi)]
        private static extern int setenv(string name, string value, int overwrite);

        [DllImport("libggml", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        private static extern void ggml_backend_load_all_from_path(string dirPath);

        [DllImport("libggml", CallingConvention = CallingConvention.Cdecl)]
        private static extern UIntPtr ggml_backend_dev_count();

        [DllImport("libggml", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr ggml_backend_dev_get(UIntPtr index);

        [DllImport("libggml", CallingConvention = CallingConvention.Cdecl)]
        private static extern IntPtr ggml_backend_dev_description(IntPtr device);

        private void LoadModelManual()
        {
            var ggufFile = ResolveGgufPath(ModelPath);
            if (string.IsNullOrEmpty(ggufFile) || !File.Exists(ggufFile))
                throw new FileNotFoundException($"No se encontró ningún archivo .gguf en '{ModelPath}'");

            // Limpiar capas de Steam y forzar el driver Vulkan RADV nativo de Arch Linux
            unsetenv("VK_LAYER_PATH");
            setenv("DISABLE_VK_LAYER_VALVE_steam_overlay_1", "1", 1);
            setenv("DISABLE_VK_LAYER_VALVE_steam_fossilize_1", "1", 1);

            if (File.Exists("/usr/lib/libvulkan.so.1"))
                try { NativeLibrary.Load("/usr/lib/libvulkan.so.1"); } catch { }

            string radvIcd = File.Exists("/usr/share/vulkan/icd.d/radeon_icd.x86_64.json")
                ? "/usr/share/vulkan/icd.d/radeon_icd.x86_64.json"
                : "/usr/share/vulkan/icd.d/radeon_icd.json";
            if (File.Exists(radvIcd))
            {
                setenv("VK_DRIVER_FILES", radvIcd, 1);
                setenv("VK_ICD_FILENAMES", radvIcd, 1);
                Dbg($"Vulkan ICD forzado a: {radvIcd}");
            }

            var pluginDir = Path.GetDirectoryName(typeof(Plugin).Assembly.Location) ?? ".";

            var nugetVulkan = Path.Combine(pluginDir, "runtimes", "linux-x64", "native", "vulkan");

            // Si la carpeta vulkan/ no existe junto al plugin, buscarla en el proyecto
            if (!Directory.Exists(nugetVulkan))
            {
                var projectDir = Path.GetFullPath(Path.Combine(pluginDir, "..", "..", "..", "..", ".."));
                nugetVulkan = Path.Combine(projectDir, "ClientPlugin", "bin", "Debug", "net10.0", "linux-x64", "runtimes", "linux-x64", "native", "vulkan");
            }

            var searchDirs = new[] { nugetVulkan, "/usr/local/lib/llama-vulkan", pluginDir };

            foreach (var depName in new[] { "libggml-base.so", "libggml-vulkan.so", "libggml-cpu.so", "libggml.so" })
            {
                string depPath = null;
                foreach (var dir in searchDirs)
                {
                    if (!Directory.Exists(dir)) continue;
                    depPath = Directory.GetFiles(dir, depName, SearchOption.AllDirectories).FirstOrDefault();
                    if (depPath != null) break;
                }

                if (depPath != null)
                {
                    try
                    {
                        NativeLibrary.Load(depPath);
                        Dbg($"Dependencia nativa cargada: {depPath}");
                    }
                    catch (Exception ex) { Dbg($"WARN cargando {depName}: {ex.Message}"); }
                }
            }

            var vulkanLib = File.Exists("/usr/local/lib/llama-vulkan/libllama.so")
                ? "/usr/local/lib/llama-vulkan/libllama.so"
                : Directory.GetFiles(pluginDir, "libllama.so", SearchOption.AllDirectories).FirstOrDefault();

            if (!string.IsNullOrEmpty(vulkanLib))
            {
                try
                {
                    var libDir = Path.GetDirectoryName(vulkanLib);
                    NativeLibraryConfig.All
                        .WithSearchDirectory(nugetVulkan)
                        .WithLibrary(vulkanLib, null)
                        .WithLogCallback((level, message) =>
                        {
                            if (level >= LLamaLogLevel.Info)
                                Dbg($"[llama {level}] {message.TrimEnd('\n')}");
                        });
                    Dbg($"LLamaSharp configurado con librería nativa: {vulkanLib}");

                    var prevDir = Environment.CurrentDirectory;
                    try
                    {
                        Environment.CurrentDirectory = libDir;
                        ggml_backend_load_all_from_path(libDir);
                        Dbg($"Backends ggml cargados desde: {libDir}");

                        ulong devCount = (ulong)ggml_backend_dev_count();
                        Dbg($"Dispositivos ggml detectados: {devCount}");
                        for (ulong i = 0; i < devCount; i++)
                        {
                            var dev = ggml_backend_dev_get((UIntPtr)i);
                            string desc = Marshal.PtrToStringUTF8(ggml_backend_dev_description(dev)) ?? "?";
                            Dbg($"  Device[{i}]: {desc}");
                        }
                    }
                    catch (Exception ex)
                    {
                        Dbg("WARN ggml_backend_load_all_from_path: " + ex.Message);
                    }
                    finally
                    {
                        Environment.CurrentDirectory = prevDir;
                    }
                }
                catch (Exception ex) { Dbg("WARN WithLibrary: " + ex.Message); }
            }

            _modelParams = new ModelParams(ggufFile)
            {
                ContextSize = ContextSize,
                GpuLayerCount = 99,
                MainGpu = 0,
                // UseMemorymap = false,
                Threads = 4,
                BatchSize = 512,
                FlashAttention = false
            };

            Dbg($"Cargando modelo GGUF en GPU Vulkan (Context={ContextSize}): {ggufFile}");
            _llamaModel = LLamaWeights.LoadFromFile(_modelParams);

            string sysInfo = Marshal.PtrToStringUTF8(NativeApi.llama_print_system_info()) ?? "";
            Dbg($"Sistema llama.cpp: {sysInfo}");
        }

        private static string ResolveGgufPath(string path)
        {
            if (File.Exists(path) && path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
                return path;

            if (Directory.Exists(path))
                return Directory.GetFiles(path, "*.gguf", SearchOption.TopDirectoryOnly).FirstOrDefault();

            return null;
        }

        private string GenerateShort(string system, string user, int maxNewTokens)
        {
            lock (_inferenceLock)
            {
                return GenerateShortAsync(system, user, maxNewTokens).GetAwaiter().GetResult();
            }
        }

        private async Task<string> GenerateShortAsync(string system, string user, int maxNewTokens)
        {
            if (_llamaModel == null || _modelParams == null)
                return "Error: Modelo no cargado.";

            try
            {
                var executor = new StatelessExecutor(_llamaModel, _modelParams);
                string promptToRun = $"<|im_start|>system\n{system}<|im_end|>\n<|im_start|>user\n{user}<|im_end|>\n<|im_start|>assistant\n";

                var inferenceParams = new InferenceParams
                {
                    MaxTokens = Math.Min(maxNewTokens, 350),
                    AntiPrompts = new List<string> { "<|im_end|>", "<|endoftext|>", "\nOrder:", "\nUser:" },
                    SamplingPipeline = new DefaultSamplingPipeline
                    {
                        Temperature = 0.0f,
                        TopK = 1
                    }
                };

                var sb = new StringBuilder();
                await foreach (var piece in executor.InferAsync(promptToRun, inferenceParams))
                {
                    sb.Append(piece);
                    if (IsJsonComplete(sb.ToString()))
                        break;
                }

                return sb.ToString()
                    .Replace("<|im_end|>", "")
                    .Replace("<|endoftext|>", "")
                    .Trim();
            }
            catch (Exception ex)
            {
                Dbg("ERROR GenerateShort: " + ex);
                return "Error: " + ex.Message;
            }
        }

        public string GenerateManual(string userPrompt, string gridContext)
        {
            var user = string.IsNullOrEmpty(gridContext) ? userPrompt : $"{gridContext}\nUser: {userPrompt}";
            return GenerateShort(PlannerSystemPrompt, user, 350);
        }

        private static bool IsJsonComplete(string text)
        {
            int brace = 0, bracket = 0;
            bool seenOpen = false;
            foreach (char c in text)
            {
                if (c == '{') { brace++; seenOpen = true; }
                else if (c == '}') brace--;
                else if (c == '[') { bracket++; seenOpen = true; }
                else if (c == ']') bracket--;
            }
            return seenOpen && brace == 0 && bracket == 0;
        }

        private void DisposeInference()
        {
            try { _llamaModel?.Dispose(); } catch { }
            _llamaModel = null;
            _modelParams = null;
        }
    }
}
