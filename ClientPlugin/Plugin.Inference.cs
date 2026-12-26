using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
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
        private LLamaContext _llamaContext;
        private ModelParams _modelParams;

        private readonly object _inferenceLock = new object();

        private const uint ContextSize = 16000;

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

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
                ConfigureLinuxVulkan();

            var pluginDir = Path.GetDirectoryName(typeof(Plugin).Assembly.Location) ?? ".";
            var rid = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "win-x64" : "linux-x64";
            var nativeRoot = Path.Combine(pluginDir, "runtimes", rid, "native");
            var vulkanDir = Path.Combine(nativeRoot, "vulkan");
            var cudaDir = Path.Combine(nativeRoot, "cuda12");

            var searchDirs = new List<string>();
            if (Directory.Exists(vulkanDir)) searchDirs.Add(vulkanDir);
            if (Directory.Exists(cudaDir)) searchDirs.Add(cudaDir);
            searchDirs.Add(nativeRoot);
            searchDirs.Add(pluginDir);

            var searchArray = searchDirs.ToArray();
            Dbg("Directorios de búsqueda nativa: " + string.Join(", ", searchArray));

            var libName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "llama.dll" : "libllama.so";
            string llamaPath = null;
            foreach (var dir in searchArray)
            {
                if (!Directory.Exists(dir)) continue;
                var candidate = Directory.GetFiles(dir, libName, SearchOption.AllDirectories).FirstOrDefault();
                if (candidate != null) { llamaPath = candidate; break; }
            }

            if (llamaPath == null)
                throw new FileNotFoundException($"No se encontró '{libName}' en {string.Join(", ", searchArray)}");

            var libDir = Path.GetDirectoryName(llamaPath);
            Dbg($"LLamaSharp usando librería nativa: {llamaPath}");

            if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            {
                foreach (var dep in new[] { "libggml-base.so", "libggml-vulkan.so", "libggml-cpu.so", "libggml.so" })
                {
                    var depPath = Directory.GetFiles(libDir, dep, SearchOption.AllDirectories).FirstOrDefault();
                    if (depPath != null)
                    {
                        try { NativeLibrary.Load(depPath); Dbg($"Dependencia cargada: {depPath}"); }
                        catch (Exception ex) { Dbg($"WARN {dep}: {ex.Message}"); }
                    }
                }

                try
                {
                    var prev = Environment.CurrentDirectory;
                    Environment.CurrentDirectory = libDir;
                    ggml_backend_load_all_from_path(libDir);
                    Environment.CurrentDirectory = prev;
                    ulong devCount = (ulong)ggml_backend_dev_count();
                    Dbg($"Dispositivos ggml detectados: {devCount}");
                    for (ulong i = 0; i < devCount; i++)
                    {
                        var dev = ggml_backend_dev_get((UIntPtr)i);
                        string desc = Marshal.PtrToStringUTF8(ggml_backend_dev_description(dev)) ?? "?";
                        Dbg($"  Device[{i}]: {desc}");
                    }
                }
                catch (Exception ex) { Dbg("WARN ggml_backend_load_all_from_path: " + ex.Message); }
            }

            NativeLibraryConfig.All
                .WithSearchDirectory(libDir)
                .WithLibrary(libName, llamaPath)
                .WithLogCallback((level, message) =>
                {
                    if (level >= LLamaLogLevel.Info)
                        Dbg($"[llama {level}] {message.TrimEnd('\n')}");
                });

            _modelParams = new ModelParams(ggufFile)
            {
                ContextSize = ContextSize,
                GpuLayerCount = 99,
                MainGpu = 0,
                Threads = 2,
                BatchSize = 200,
                UBatchSize = 200,
                FlashAttention = true
            };

            Dbg($"Cargando modelo GGUF (Context={ContextSize}, Batch=64, FlashAttn=true): {ggufFile}");
            _llamaModel = LLamaWeights.LoadFromFile(_modelParams);

            string sysInfo = Marshal.PtrToStringUTF8(NativeApi.llama_print_system_info()) ?? "";
            Dbg($"Sistema llama.cpp: {sysInfo}");
        }

        private void ConfigureLinuxVulkan()
        {
            unsetenv("VK_LAYER_PATH");
            setenv("DISABLE_VK_LAYER_VALVE_steam_overlay_1", "1", 1);
            setenv("DISABLE_VK_LAYER_VALVE_steam_fossilize_1", "1", 1);

            if (File.Exists("/usr/lib/libvulkan.so.1"))
                try { NativeLibrary.Load("/usr/lib/libvulkan.so.1"); } catch { }

            string[] icdCandidates =
            {
                "/usr/share/vulkan/icd.d/radeon_icd.x86_64.json",
                "/usr/share/vulkan/icd.d/radeon_icd.json",
                "/usr/share/vulkan/icd.d/nvidia_icd.x86_64.json",
                "/usr/share/vulkan/icd.d/nvidia_icd.json",
                "/etc/vulkan/icd.d/nvidia_icd.json",
            };
            foreach (var icd in icdCandidates)
            {
                if (File.Exists(icd))
                {
                    setenv("VK_DRIVER_FILES", icd, 1);
                    setenv("VK_ICD_FILENAMES", icd, 1);
                    Dbg($"Vulkan ICD forzado a: {icd}");
                    break;
                }
            }
        }

        private static string ResolveGgufPath(string path)
        {
            if (File.Exists(path) && path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
                return path;
            if (Directory.Exists(path))
                return Directory.GetFiles(path, "*.gguf", SearchOption.TopDirectoryOnly).FirstOrDefault();
            return null;
        }

        private string GenerateConversational(string system, string user, int maxNewTokens)
        {
            lock (_inferenceLock)
            {
                return GenerateConversationalAsync(system, user, maxNewTokens).GetAwaiter().GetResult();
            }
        }

        private async Task<string> GenerateConversationalAsync(string system, string user, int maxNewTokens)
        {
            if (_llamaModel == null || _modelParams == null)
                return "Error: Modelo no cargado.";

            try
            {
                Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
                GC.Collect();
                GC.WaitForPendingFinalizers();
                var executor = new StatelessExecutor(_llamaModel, _modelParams);
                string promptToRun = $"<|im_start|>system\n{system}<|im_end|>\n<|im_start|>user\n{user}\n/no_think<|im_end|>\n<|im_start|>assistant\n";

                var inferenceParams = new InferenceParams
                {
                    MaxTokens = maxNewTokens,
                    AntiPrompts = new List<string> { "<|im_end|>", "<|endoftext|>", "\nCapitán:", "\nUser:" },
                    SamplingPipeline = new DefaultSamplingPipeline
                    {
                        Temperature = 0.65f,
                        TopP = 0.9f
                    }
                };

                var sb = new StringBuilder();
                await foreach (var piece in executor.InferAsync(promptToRun, inferenceParams))
                {
                    sb.Append(piece);
                    await Task.Delay(5);
                }

                return StripThinkBlocks(sb.ToString());
            }
            catch (Exception ex)
            {
                Dbg("ERROR GenerateConversational: " + ex);
                return "Error: " + ex.Message;
            }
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

            var sw = Stopwatch.StartNew();
            try
            {
                Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
                GC.Collect();
                GC.WaitForPendingFinalizers();
                var executor = new StatelessExecutor(_llamaModel, _modelParams);
                string promptToRun = $"<|im_start|>system\n{system}<|im_end|>\n<|im_start|>user\n{user}\n/no_think<|im_end|>\n<|im_start|>assistant\n";

                RecordInferenceStart(promptToRun);

                var inferenceParams = new InferenceParams
                {
                    MaxTokens = Math.Min(maxNewTokens, 600),
                    AntiPrompts = new List<string> { "<|im_end|>", "<|endoftext|>", "\nOrder:", "\nUser:" },
                    SamplingPipeline = new DefaultSamplingPipeline
                    {
                        Temperature = 0.0f,
                        TopK = 1,
                        RepeatPenalty = 1.15f
                    }
                };

                var sb = new StringBuilder();
                int tokenCount = 0;
                await foreach (var piece in executor.InferAsync(promptToRun, inferenceParams))
                {
                    sb.Append(piece);
                    tokenCount++;
                    string currentClean = StripThinkBlocks(sb.ToString());
                    if (IsJsonComplete(currentClean)) break;
                    await Task.Delay(5);
                }

                sw.Stop();
                string finalOutput = StripThinkBlocks(sb.ToString());
                RecordInferenceEnd(finalOutput, tokenCount, sw.ElapsedMilliseconds);
                return finalOutput;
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
            return GenerateShort(PlannerSystemPrompt, user, 600);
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

        private static string StripThinkBlocks(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string cleaned = Regex.Replace(
                text, @"<think>[\s\S]*?</think>", "", RegexOptions.IgnoreCase);
            int openIdx = cleaned.IndexOf("<think>", StringComparison.OrdinalIgnoreCase);
            if (openIdx >= 0)
                cleaned = cleaned.Substring(0, openIdx);
            return cleaned.Replace("<|im_end|>", "").Replace("<|endoftext|>", "").Trim();
        }

        private void DisposeInference()
        {
            try { _llamaContext?.Dispose(); } catch { }
            try { _llamaModel?.Dispose(); } catch { }
            _llamaContext = null;
            _llamaModel = null;
            _modelParams = null;
        }
    }
}
