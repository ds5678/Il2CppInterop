using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using Il2CppInterop.Common;
using Il2CppInterop.Runtime.Injection.NativeAnalysis;
using Microsoft.Extensions.Logging;

namespace Il2CppInterop.Runtime.Injection;

internal static class Il2CppModule
{
    private static readonly string[] s_ModuleNames = ["GameAssembly.dll", "GameAssembly.dylib", "GameAssembly.so", "UserAssembly.dll", "libil2cpp.so"];

    private static readonly Lazy<ProcessModule> s_Module = new(() => Process.GetCurrentProcess()
        .Modules.OfType<ProcessModule>()
        .Single(x => x.ModuleName != null && s_ModuleNames.Any(name => string.Equals(x.ModuleName, name, StringComparison.OrdinalIgnoreCase))));

    private static readonly Lazy<IntPtr> s_Handle = new(() => NativeLibrary.Load("GameAssembly", typeof(Il2CppModule).Assembly, null));

    private static readonly Lazy<Arm64Il2CppLocator> s_Arm64Locator = new(CreateArm64Locator);

    internal static ProcessModule Module => s_Module.Value;

    private static IntPtr Handle => s_Handle.Value;

    /// <summary>True when the internal hook targets must be located with the ARM64 analysis instead of the x86 one.</summary>
    internal static bool IsArm64 => RuntimeInformation.ProcessArchitecture == Architecture.Arm64;

    /// <summary>Locator for internal IL2CPP functions on ARM64 (ELF images: Android and Linux).</summary>
    internal static Arm64Il2CppLocator Arm64Locator => s_Arm64Locator.Value;

    internal static IntPtr GetExport(string name)
    {
        if (!TryGetExport(name, out var address))
        {
            throw new NotSupportedException($"Couldn't find {name} in the IL2CPP module's exports");
        }

        return address;
    }

    internal static bool TryGetExport(string name, out IntPtr address)
    {
        return NativeLibrary.TryGetExport(Handle, name, out address);
    }

    private static Arm64Il2CppLocator CreateArm64Locator()
    {
        // Any export will do to find the image the IL2CPP API lives in.
        var anchor = GetExport(nameof(IL2CPP.il2cpp_class_from_name));
        if (!NativeModuleInfo.TryGetImageBase(anchor, out var imageBase))
        {
            // Fall back to the process module list (/proc/self/maps on Linux and Android)
            imageBase = Module.BaseAddress;
        }

        ElfImage image;
        try
        {
            image = ElfImage.FromLoadedModule(imageBase);
        }
        catch (BadImageFormatException e)
        {
            throw new PlatformNotSupportedException(
                "Locating IL2CPP internals on ARM64 is only supported for ELF images (Android and Linux)", e);
        }

        Logger.Instance.LogTrace("IL2CPP image at 0x{ImageBase}, load bias 0x{LoadBias}", imageBase.ToInt64().ToString("X"), image.LoadBias.ToString("X"));

        return new Arm64Il2CppLocator(
            image,
            name => TryGetExport(name, out var address) ? (ulong)address : 0,
            message => Logger.Instance.LogTrace("[ARM64] {Message}", message));
    }
}
