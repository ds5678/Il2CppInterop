using System;
using System.Runtime.InteropServices;

namespace Il2CppInterop.Runtime.Injection.NativeAnalysis;

/// <summary>Finds the image a loaded code address belongs to, via <c>dladdr</c> (Android, Linux, macOS).</summary>
internal static unsafe class NativeModuleInfo
{
    [StructLayout(LayoutKind.Sequential)]
    private struct DlInfo
    {
        public IntPtr dli_fname;
        public IntPtr dli_fbase;
        public IntPtr dli_sname;
        public IntPtr dli_saddr;
    }

    // dladdr lives in libdl on Android and older glibc, in libc on glibc 2.34+ and libSystem on macOS.
    private static readonly string[] s_Libraries = ["libdl.so", "libdl.so.2", "libc.so.6", "libc.so", "/usr/lib/libSystem.B.dylib"];

    private static readonly Lazy<IntPtr> s_Dladdr = new(() =>
    {
        if (OperatingSystem.IsWindows())
            return IntPtr.Zero;
        foreach (var library in s_Libraries)
        {
            if (NativeLibrary.TryLoad(library, out var handle) && NativeLibrary.TryGetExport(handle, "dladdr", out var dladdr))
                return dladdr;
        }

        return IntPtr.Zero;
    });

    /// <summary>
    /// Gets the address the image containing <paramref name="address"/> is mapped at (where its file header is), or
    /// returns false if <c>dladdr</c> isn't available or doesn't know the address.
    /// </summary>
    public static bool TryGetImageBase(IntPtr address, out IntPtr imageBase) => TryGetImage(address, out imageBase, out _);

    /// <summary>
    /// Gets the base address and path of the image containing <paramref name="address"/>. On Android, libraries
    /// loaded straight from an APK are reported as <c>/data/app/.../base.apk!/lib/arm64-v8a/libfoo.so</c>.
    /// </summary>
    public static bool TryGetImage(IntPtr address, out IntPtr imageBase, out string? path)
    {
        imageBase = IntPtr.Zero;
        path = null;
        var dladdr = s_Dladdr.Value;
        if (dladdr == IntPtr.Zero)
            return false;

        DlInfo info;
        if (((delegate* unmanaged<IntPtr, DlInfo*, int>)dladdr)(address, &info) == 0 || info.dli_fbase == IntPtr.Zero)
            return false;

        imageBase = info.dli_fbase;
        path = info.dli_fname == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(info.dli_fname);
        return true;
    }
}
