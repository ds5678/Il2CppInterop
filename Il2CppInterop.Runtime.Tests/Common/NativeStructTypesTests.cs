using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime.Injection;

namespace Il2CppInterop.Runtime.Tests.Common;

[RequiresDynamicCode("The types under test are emitted with Reflection.Emit")]
public class NativeStructTypesTests
{
    [Test]
    public void BuildsExplicitLayoutWithRealFieldTypes()
    {
        // Vector3-like: an HFA on ARM64, SSE class on System V x64
        var type = NativeStructTypes.Build("Test_Vector3", 12,
            [new(0, typeof(float)), new(4, typeof(float)), new(8, typeof(float))]);

        Assert.Multiple(() =>
        {
            Assert.That(type.IsValueType && type.IsExplicitLayout, Is.True);
            Assert.That(Marshal.SizeOf(type), Is.EqualTo(12));
            Assert.That(type.GetFields().Select(f => f.FieldType), Is.All.EqualTo(typeof(float)));
            Assert.That(type.GetFields().Select(f => (int)Marshal.OffsetOf(type, f.Name)), Is.EqualTo(new[] { 0, 4, 8 }));
        });
    }

    [Test]
    public void KeepsGapsAndTrailingPaddingWithoutPaddingFields()
    {
        // { float a; double b; byte c; } => 0, 8, 16, size 24. Padding must not become fields: a byte field next to a
        // float would change the System V classification of that eightbyte.
        var type = NativeStructTypes.Build("Test_Gaps", 24,
            [new(0, typeof(float)), new(8, typeof(double)), new(16, typeof(byte))]);

        Assert.Multiple(() =>
        {
            Assert.That(Marshal.SizeOf(type), Is.EqualTo(24));
            Assert.That(type.GetFields(), Has.Length.EqualTo(3));
            Assert.That((int)Marshal.OffsetOf(type, type.GetFields()[1].Name), Is.EqualTo(8));
        });
    }

    [Test]
    public void NestsMirroredStructs()
    {
        var vector2 = NativeStructTypes.Build("Test_Vector2", 8, [new(0, typeof(float)), new(4, typeof(float))]);
        var rect = NativeStructTypes.Build("Test_Rect", 16, [new(0, vector2), new(8, vector2)]);

        Assert.That(Marshal.SizeOf(rect), Is.EqualTo(16));
        Assert.That(rect.GetFields().Select(f => f.FieldType), Is.All.EqualTo(vector2));
    }
}
