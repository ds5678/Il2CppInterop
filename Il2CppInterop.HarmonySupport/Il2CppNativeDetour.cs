using System.Runtime.InteropServices;
using Il2CppInterop.Runtime.Injection;
using Il2CppInterop.Runtime.Startup;
using MonoMod.Core;

namespace Il2CppInterop.HarmonySupport;

internal static class Il2CppNativeDetour
{
    // Prefers the configured detour provider over MonoMod's own native detours
    public static ICoreNativeDetour Create(nint source, nint target, string description, bool apply, IDetourFactory fallback)
    {
        if (Il2CppInteropRuntime.Instance.DetourProvider is INativeDetourProvider provider)
        {
            var detour = new ProviderNativeDetour(provider, source, target, description);
            if (apply)
                detour.Apply();
            return detour;
        }

        // An absolute ARM64 jump is 16 bytes
        if (RuntimeInformation.ProcessArchitecture == Architecture.Arm64)
            NativeFunctionInfo.EnsurePatchable(source, 16, description);

        return fallback.CreateNativeDetour(new CreateNativeDetourRequest(source, target) { ApplyByDefault = apply });
    }

    private sealed class ProviderNativeDetour(INativeDetourProvider provider, nint source, nint target, string description) : ICoreNativeDetour
    {
        private IDisposable? _handle;

        public nint Source => source;
        public nint Target => target;
        public bool IsApplied => _handle != null;
        public bool HasOrigEntrypoint => _handle != null;
        public nint OrigEntrypoint { get; private set; }

        public void Apply()
        {
            if (_handle != null)
                return;

            var size = NativeFunctionInfo.EnsurePatchable(source, provider.MinimumPatchSize, description);
            _handle = provider.Create(source, target, size, out var trampoline);
            OrigEntrypoint = trampoline;
        }

        public void Undo()
        {
            _handle?.Dispose();
            _handle = null;
            OrigEntrypoint = 0;
        }

        public void Dispose() => Undo();
    }
}
