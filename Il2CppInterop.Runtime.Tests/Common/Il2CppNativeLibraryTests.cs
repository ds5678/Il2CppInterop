using System.Runtime.InteropServices;
using Il2CppInterop.Common;

namespace Il2CppInterop.Runtime.Tests.Common;

public class Il2CppNativeLibraryTests
{
    [Test]
    public void ImportsUseTheResolvableLibraryName()
    {
        // Every IL2CPP import must bind to ImportName, which is what the resolving handler answers for.
        var names = typeof(IL2CPP).GetMethods()
            .Select(m => m.GetCustomAttributes(typeof(LibraryImportAttribute), false).Cast<LibraryImportAttribute>().SingleOrDefault())
            .Where(a => a != null)
            .Select(a => a!.LibraryName)
            .Distinct()
            .ToArray();

        Assert.That(names, Is.EqualTo(new[] { Il2CppNativeLibrary.ImportName }));
    }

    [Test]
    public void WriteBarriersAreOffWithoutAnIl2CppLibrary()
    {
        Assert.That(() => IL2CPP.UsesWriteBarriers, Throws.Nothing);
        Assert.That(IL2CPP.UsesWriteBarriers, Is.False);
    }

    [Test]
    public void SetHandleRejectsNull()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Il2CppNativeLibrary.SetHandle(0));
    }
}
