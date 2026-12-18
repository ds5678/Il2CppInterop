using System;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using Il2CppInterop.Common;
using Il2CppInterop.Runtime.Injection.NativeAnalysis;
using Microsoft.Extensions.Logging;

namespace Il2CppInterop.Runtime.Injection.Hooks;

/// <summary>
/// Android only: guards Unity's <c>scripting_method_invoke</c> (in libunity.so) against a null method.
/// </summary>
/// <remarks>
/// <para>
/// When the engine invokes a managed method that was stripped from the build (for example a message on an injected
/// type), it ends up calling <c>scripting_method_invoke</c> with a null <c>ScriptingMethodPtr</c> and crashes. The
/// detour returns null for that case instead.
/// </para>
/// <para>
/// <c>scripting_method_invoke</c> isn't exported, and release builds of libunity.so have no <c>.symtab</c>. The
/// LemonLoader patcher replaces libunity.so with Unity's unstripped build of the same version, whose
/// <c>.symtab</c> has it; since <c>.symtab</c> isn't mapped, it's read from the file on disk (or from the APK, for
/// libraries loaded from inside it). Before trusting the file, we check that its <c>JNI_OnLoad</c> lines up with
/// the one in memory. With a stock libunity.so the hook is skipped with a warning.
/// </para>
/// </remarks>
internal unsafe class ScriptingMethodInvoke_Hook : Hook<ScriptingMethodInvoke_Hook.MethodDelegate>
{
    private const string LibraryName = "libunity.so";
    private const string AnchorSymbol = "JNI_OnLoad";

    // ScriptingObjectPtr scripting_method_invoke(ScriptingMethodPtr, ScriptingObjectPtr, ScriptingArguments&, ScriptingExceptionPtr*, bool)
    private const string TargetSymbol =
        "_Z23scripting_method_invoke18ScriptingMethodPtr18ScriptingObjectPtrR18ScriptingArgumentsP21ScriptingExceptionPtrb";

    private bool _loggedNullMethod;

    public override string TargetMethodName => "scripting_method_invoke";
    public override MethodDelegate GetDetour() => Hook;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate void* MethodDelegate(void* method, void* obj, void* arguments, void* exception, [MarshalAs(UnmanagedType.U1)] bool convertArguments);

    private void* Hook(void* method, void* obj, void* arguments, void* exception, bool convertArguments)
    {
        if (method == null)
        {
            if (!_loggedNullMethod)
            {
                _loggedNullMethod = true;
                Logger.Instance.LogWarning("scripting_method_invoke was called with a null method (stripped?); returning null");
            }

            return null;
        }

        return Original(method, obj, arguments, exception, convertArguments);
    }

    /// <summary>This hook is optional: a missing target is logged instead of aborting injection.</summary>
    public override void TargetMethodNotFound()
    {
        Logger.Instance.LogWarning(
            "scripting_method_invoke wasn't found (libunity.so without symbols?); calls to stripped methods may crash");
    }

    [RequiresUnreferencedCode("")]
    [RequiresDynamicCode("")]
    public override IntPtr FindTargetMethod()
    {
        try
        {
            return FindTargetMethodCore();
        }
        catch (Exception e)
        {
            Logger.Instance.LogWarning("Couldn't locate scripting_method_invoke: {Error}", e.Message);
            return IntPtr.Zero;
        }
    }

    private static IntPtr FindTargetMethodCore()
    {
        if (!NativeLibrary.TryLoad(LibraryName, out var handle) || !NativeLibrary.TryGetExport(handle, AnchorSymbol, out var anchor))
        {
            Logger.Instance.LogTrace("{Library} or its {Anchor} export isn't available", LibraryName, AnchorSymbol);
            return IntPtr.Zero;
        }

        if (!NativeModuleInfo.TryGetImage(anchor, out var imageBase, out var path) || string.IsNullOrEmpty(path))
        {
            if (!TryFindMappingFromProcMaps(anchor, out imageBase, out path))
                return IntPtr.Zero;
        }

        var loadBias = ElfImage.FromLoadedModule(imageBase).LoadBias;
        Logger.Instance.LogTrace("{Library}: {Path}, base 0x{Base}, load bias 0x{Bias}", LibraryName, path,
            imageBase.ToInt64().ToString("X"), loadBias.ToString("X"));

        var symbols = ElfFileSymbols.Find(path!, AnchorSymbol, TargetSymbol);

        // Make sure the file we read is the library that is actually loaded.
        if (!symbols.TryGetValue(AnchorSymbol, out var fileAnchor) || loadBias + fileAnchor.Value != (ulong)anchor)
        {
            Logger.Instance.LogWarning("{Path} doesn't match the loaded {Library}; not hooking scripting_method_invoke", path, LibraryName);
            return IntPtr.Zero;
        }

        if (!symbols.TryGetValue(TargetSymbol, out var target))
            return IntPtr.Zero;

        if (target.Size != 0 && target.Size < (ulong)Arm64Il2CppLocator.MinimumHookableSize)
        {
            Logger.Instance.LogWarning("scripting_method_invoke is only {Size} bytes long; not hooking it", target.Size);
            return IntPtr.Zero;
        }

        return (IntPtr)(long)(loadBias + target.Value);
    }

    /// <summary>Fallback when dladdr isn't usable: find the file mapping that contains <paramref name="address"/>.</summary>
    private static bool TryFindMappingFromProcMaps(IntPtr address, out IntPtr imageBase, out string? path)
    {
        imageBase = IntPtr.Zero;
        path = null;
        if (!File.Exists("/proc/self/maps"))
            return false;

        string? mappedPath = null;
        foreach (var line in File.ReadLines("/proc/self/maps"))
        {
            // start-end perms offset dev inode path
            var parts = line.Split(' ', 6, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 6) continue;
            var range = parts[0].Split('-');
            var start = ulong.Parse(range[0], NumberStyles.HexNumber);
            var end = ulong.Parse(range[1], NumberStyles.HexNumber);
            if ((ulong)address >= start && (ulong)address < end)
            {
                mappedPath = parts[5].Trim();
                break;
            }
        }

        if (mappedPath == null || !mappedPath.EndsWith(".so", StringComparison.Ordinal))
            return false;

        // The ELF header lives in the lowest mapping of the file with file offset 0.
        foreach (var line in File.ReadLines("/proc/self/maps"))
        {
            var parts = line.Split(' ', 6, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 6 || parts[5].Trim() != mappedPath || ulong.Parse(parts[2], NumberStyles.HexNumber) != 0)
                continue;
            imageBase = (IntPtr)(long)ulong.Parse(parts[0].Split('-')[0], NumberStyles.HexNumber);
            path = mappedPath;
            return true;
        }

        return false;
    }
}
