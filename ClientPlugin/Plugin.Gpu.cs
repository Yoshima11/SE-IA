using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;

namespace ClientPlugin
{
    public partial class Plugin
    {
        private enum GpuType { None, Nvidia, Amd }

        private static bool _resolverRegistered;
        private static string _loadedOrtPath;

        private static GpuType DetectGpu()
        {
            try
            {
                if (File.Exists("/proc/driver/nvidia/version"))
                    return GpuType.Nvidia;

                if (Directory.Exists("/sys/class/drm"))
                {
                    foreach (var dir in Directory.GetDirectories("/sys/class/drm"))
                    {
                        var vendorFile = Path.Combine(dir, "device", "vendor");
                        if (File.Exists(vendorFile))
                        {
                            var vendor = File.ReadAllText(vendorFile).Trim();
                            if (vendor == "0x1002") return GpuType.Amd;
                        }
                    }
                }
            }
            catch { }
            return GpuType.None;
        }

        private static string GetPluginDir()
        {
            try { return Path.GetDirectoryName(typeof(Plugin).Assembly.Location) ?? "."; }
            catch { return "."; }
        }

        private static string ExtractNativeLib(string resourceSuffix, string outFileName)
        {
            var assembly = typeof(Plugin).Assembly;
            var resource = assembly.GetManifestResourceNames()
                .FirstOrDefault(n => n.EndsWith(resourceSuffix, StringComparison.OrdinalIgnoreCase));
            if (resource == null) return null;

            var outDir = Path.Combine(Path.GetTempPath(), "SeAiController", "native");
            Directory.CreateDirectory(outDir);
            var outPath = Path.Combine(outDir, outFileName);

            if (!File.Exists(outPath) || new FileInfo(outPath).Length == 0)
            {
                using var stream = assembly.GetManifestResourceStream(resource);
                if (stream == null) return null;
                using var file = File.Create(outPath);
                stream.CopyTo(file);
            }
            return outPath;
        }

        private static string EnsureOnnxRuntimeLoaded(string subfolderHint)
        {
            if (_loadedOrtPath != null) return _loadedOrtPath;

            string libName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
                ? "onnxruntime.dll"
                : "libonnxruntime.so";

            // 1) Try resource extraction (preferred, self-contained)
            string path = ExtractNativeLib(libName, libName);
            if (path != null)
            {
                NativeLibrary.Load(path);
                _loadedOrtPath = path;
                Dbg("ONNX Runtime extraída y cargada: " + path);
                RegisterOnnxResolver(path);
                return path;
            }

            // 2) Try file next to plugin
            var baseDir = GetPluginDir();
            var candidates = new[]
            {
                Path.Combine(baseDir, "native", subfolderHint, libName),
                Path.Combine(baseDir, subfolderHint, libName),
                Path.Combine(baseDir, libName),
            };
            foreach (var c in candidates)
            {
                if (File.Exists(c))
                {
                    NativeLibrary.Load(c);
                    _loadedOrtPath = c;
                    Dbg("ONNX Runtime cargada desde: " + c);
                    RegisterOnnxResolver(c);
                    return c;
                }
            }

            Dbg("No se encontró " + libName);
            return null;
        }

        private static void RegisterOnnxResolver(string libPath)
        {
            if (_resolverRegistered) return;
            _resolverRegistered = true;

            NativeLibrary.SetDllImportResolver(
                typeof(Microsoft.ML.OnnxRuntime.SessionOptions).Assembly,
                (libraryName, assembly, searchPath) =>
                {
                    if (libraryName == "onnxruntime" || libraryName == "onnxruntime.dll")
                    {
                        if (NativeLibrary.TryLoad(libPath, out var handle))
                            return handle;
                    }
                    return IntPtr.Zero;
                });
        }
    }
}
