using Il2CppInterop.Runtime.Injection;

namespace Il2CppInterop.Runtime.Tests.Common;

public class NativeFunctionInfoTests
{
    [Test]
    public void AcceptsFunctionsAtLeastTheMinimumSize()
    {
        Assert.DoesNotThrow(() => NativeFunctionInfo.Check(0x1000, 0x1000, 16, 16, "Foo::Bar"));
        Assert.DoesNotThrow(() => NativeFunctionInfo.Check(0x1000, 0x1000, 4, 4, "Foo::Bar"));
    }

    [Test]
    public void RefusesFunctionsSmallerThanTheMinimum()
    {
        var e = Assert.Throws<InvalidOperationException>(() => NativeFunctionInfo.Check(0x1000, 0x1000, 8, 16, "Foo::get_Bar"));
        Assert.That(e!.Message, Does.Contain("Foo::get_Bar").And.Contain("8 bytes").And.Contain("16"));
    }

    [Test]
    public void RefusesAddressesInsideAFunction()
    {
        var e = Assert.Throws<InvalidOperationException>(() => NativeFunctionInfo.Check(0x1008, 0x1000, 64, 16, "Foo::Bar"));
        Assert.That(e!.Message, Does.Contain("not at its start"));
    }

    [Test]
    public void SizeIsUnknownWithoutAnIl2CppModule()
    {
        // No IL2CPP library in the test process: the lookup must answer "unknown", not throw
        Assert.That(NativeFunctionInfo.TryGetFunction(0x1000, out _, out _), Is.False);
        Assert.That(NativeFunctionInfo.EnsurePatchable(0x1000, 16, "Foo::Bar"), Is.EqualTo(0));
    }
}
