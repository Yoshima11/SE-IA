#define HAS_PRELOADER_PATCHES

#if HAS_PRELOADER_PATCHES

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Mono.Cecil;

// DO NOT USE A NAMESPACE HERE!
// CRITICAL: Using a namespace here will prevent Pulsar from finding the Preloader class.
// INTENTIONALLY COMMENTED OUT: namespace ClientPlugin;

public class Preloader
{
    [DllImport("libc", SetLastError = true)]
    private static extern int unsetenv(string name);

    [DllImport("libc", SetLastError = true, CharSet = CharSet.Ansi)]
    private static extern int setenv(string name, string value, int overwrite);

    static Preloader()
    {
        ApplyVulkanWorkaround();
    }

    public static IEnumerable<string> TargetDLLs { get; } =
    [
        "Sandbox.Game.dll",
    ];

    // Runs before any of the preloader patches of any of the plugins
    public static void Initialize()
    {
        ApplyVulkanWorkaround();
    }

    private static void ApplyVulkanWorkaround()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) return;

        try
        {
            unsetenv("VK_LAYER_PATH");
            setenv("DISABLE_VK_LAYER_VALVE_steam_overlay_1", "1", 1);
            setenv("DISABLE_VK_LAYER_VALVE_steam_fossilize_1", "1", 1);

            string[] icdCandidates =
            {
                "/usr/share/vulkan/icd.d/radeon_icd.x86_64.json",
                "/usr/share/vulkan/icd.d/radeon_icd.json",
            };
            foreach (var icd in icdCandidates)
            {
                if (File.Exists(icd))
                {
                    setenv("VK_DRIVER_FILES", icd, 1);
                    setenv("VK_ICD_FILENAMES", icd, 1);
                    break;
                }
            }
        }
        catch { }
    }

    public static void Patch(AssemblyDefinition assembly)
    {
    }

    public static void Finish()
    {
    }
}

#endif
