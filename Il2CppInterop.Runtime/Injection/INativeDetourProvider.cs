using System;

namespace Il2CppInterop.Runtime.Injection;

/// <summary>
/// Optional extension of <see cref="IDetourProvider"/> for providers that patch raw function pointers. When the
/// configured provider implements it, Harmony patches on IL2CPP methods are applied through it as well, and the size of
/// the patched function is passed along when known.
/// </summary>
public interface INativeDetourProvider : IDetourProvider
{
    /// <summary>Smallest function, in bytes, that this provider can patch without overwriting the next one.</summary>
    int MinimumPatchSize { get; }

    /// <param name="original">The function to detour.</param>
    /// <param name="target">The function to redirect to.</param>
    /// <param name="functionSize">Size of the function at <paramref name="original"/> in bytes, or 0 if unknown.</param>
    /// <param name="trampoline">Entry point that calls the original function.</param>
    IDisposable Create(nint original, nint target, int functionSize, out nint trampoline);
}
