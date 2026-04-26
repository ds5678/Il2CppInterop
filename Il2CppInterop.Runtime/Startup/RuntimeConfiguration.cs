using AssetRipper.Primitives;
using Il2CppInterop.Runtime.Injection;

namespace Il2CppInterop.Runtime.Startup;

public record RuntimeConfiguration
{
    public UnityVersion UnityVersion { get; init; }
    public IDetourProvider DetourProvider { get; init; }
}
