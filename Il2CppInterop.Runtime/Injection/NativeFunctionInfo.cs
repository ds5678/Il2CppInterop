using System;

namespace Il2CppInterop.Runtime.Injection;

/// <summary>Bounds of native functions in the IL2CPP module, where the platform makes them available.</summary>
public static class NativeFunctionInfo
{
    /// <summary>
    /// Finds the function containing <paramref name="address"/> in the IL2CPP module. Currently only supported for ELF
    /// images (Android and Linux), using their unwind tables.
    /// </summary>
    public static bool TryGetFunction(nint address, out nint start, out int size)
    {
        start = 0;
        size = 0;
        if (!Il2CppModule.TryGetFunction((ulong)address, out var functionStart, out var functionSize) || functionSize > int.MaxValue)
            return false;

        start = (nint)functionStart;
        size = (int)functionSize;
        return true;
    }

    /// <summary>
    /// Throws if the function starting at <paramref name="address"/> is known to be smaller than
    /// <paramref name="minimumPatchSize"/>, since patching it would overwrite the next function.
    /// </summary>
    /// <returns>The size of the function, or 0 if unknown.</returns>
    public static int EnsurePatchable(nint address, int minimumPatchSize, string description)
    {
        if (!TryGetFunction(address, out var start, out var size))
            return 0;

        Check(address, start, size, minimumPatchSize, description);
        return size;
    }

    internal static void Check(nint address, nint start, int size, int minimumPatchSize, string description)
    {
        if (start != address)
            throw new InvalidOperationException($"Can't patch {description}: 0x{address:X} is inside the function at 0x{start:X}, not at its start");

        if (size < minimumPatchSize)
            throw new InvalidOperationException(
                $"Can't patch {description}: the function at 0x{address:X} is {size} bytes, but the detour provider needs {minimumPatchSize}");
    }
}
