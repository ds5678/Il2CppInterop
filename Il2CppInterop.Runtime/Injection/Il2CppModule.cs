using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using Il2CppInterop.Common;
using Il2CppInterop.Runtime.Injection.NativeAnalysis;
using Il2CppInterop.Runtime.Startup;
using Microsoft.Extensions.Logging;

namespace Il2CppInterop.Runtime.Injection;

internal static class Il2CppModule
{
    private static readonly string[] s_ModuleNames = ["GameAssembly.dll", "GameAssembly.dylib", "GameAssembly.so", "UserAssembly.dll", "libil2cpp.so"];

    private static readonly Lazy<ProcessModule> s_Module = new(FindModule);

    private static readonly Lazy<ElfImage?> s_ElfImage = new(LoadElfImage);

    private static readonly Lazy<EhFrameFunctionTable?> s_FunctionTable = new(() => s_ElfImage.Value is { } image ? EhFrameFunctionTable.TryCreate(image) : null);

    private static readonly Lazy<Arm64Il2CppLocator> s_Arm64Locator = new(CreateArm64Locator);

    internal static ProcessModule Module => s_Module.Value;

    private static IntPtr Handle => Il2CppNativeLibrary.Handle;

    internal static bool IsArm64 => RuntimeInformation.ProcessArchitecture == Architecture.Arm64;

    internal static Arm64Il2CppLocator Arm64Locator => s_Arm64Locator.Value;

    // 16 bytes is the usual ARM64 absolute detour (ldr x17, #8; br x17; .quad target)
    internal static int MinimumPatchSize =>
        Il2CppInteropRuntime.Instance.DetourProvider is INativeDetourProvider provider ? provider.MinimumPatchSize : Arm64Il2CppLocator.MinimumHookableSize;

    internal static bool TryGetFunction(ulong address, out ulong start, out ulong size)
    {
        start = size = 0;
        return s_FunctionTable.Value is { } table && table.TryFindFunction(address, out start, out size);
    }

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

    // On Linux and Android, searching modules by name could lead to multiple results for the same library, this checks a different way.
    private static ProcessModule FindModule()
    {
        var modules = Process.GetCurrentProcess().Modules.OfType<ProcessModule>().ToList();
        if (TryGetExport(nameof(IL2CPP.il2cpp_class_from_name), out var anchor))
        {
            var containing = modules.FirstOrDefault(m =>
                (ulong)anchor >= (ulong)m.BaseAddress && (ulong)anchor - (ulong)m.BaseAddress < (ulong)m.ModuleMemorySize);
            if (containing != null)
                return containing;
        }

        return modules
            .Where(x => x.ModuleName != null && s_ModuleNames.Any(name => string.Equals(x.ModuleName, name, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(x => (ulong)x.BaseAddress)
            .FirstOrDefault()
            ?? throw new DllNotFoundException("Couldn't find the IL2CPP module in the process module list");
    }

    private static ElfImage? LoadElfImage()
    {
        if (OperatingSystem.IsWindows())
            return null;

        if (!Il2CppNativeLibrary.TryGetExport(nameof(IL2CPP.il2cpp_class_from_name), out var anchor) ||
            !NativeModuleInfo.TryGetImageBase(anchor, out var imageBase))
            return null;

        try
        {
            var image = ElfImage.FromLoadedModule(imageBase);
            Logger.Instance.LogTrace("IL2CPP image at 0x{ImageBase}, load bias 0x{LoadBias}", imageBase.ToInt64().ToString("X"), image.LoadBias.ToString("X"));
            return image;
        }
        catch (BadImageFormatException)
        {
            return null;
        }
    }

    private static Arm64Il2CppLocator CreateArm64Locator()
    {
        var image = s_ElfImage.Value ?? throw new PlatformNotSupportedException(
            "Locating IL2CPP internals on ARM64 is only supported for ELF images (Android and Linux)");

        return new Arm64Il2CppLocator(
            image,
            name => TryGetExport(name, out var address) ? (ulong)address : 0,
            message => Logger.Instance.LogTrace("[ARM64] {Message}", message),
            functionTable: s_FunctionTable.Value,
            minimumPatchSize: MinimumPatchSize);
    }
}
