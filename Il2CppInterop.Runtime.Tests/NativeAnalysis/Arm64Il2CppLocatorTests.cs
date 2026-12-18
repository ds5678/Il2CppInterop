using Il2CppInterop.Runtime.Injection.NativeAnalysis;
using static Il2CppInterop.Runtime.Tests.NativeAnalysis.SyntheticIl2Cpp;

namespace Il2CppInterop.Runtime.Tests.NativeAnalysis;

public class Arm64Il2CppLocatorTests
{
    private static readonly byte[] s_WithUnwindInfo = SyntheticElf.Build(withUnwindInfo: true);
    private static readonly byte[] s_WithoutUnwindInfo = SyntheticElf.Build(withUnwindInfo: false);

    private static Arm64Il2CppLocator CreateLocator(bool withUnwindInfo, out ElfImage image,
        IReadOnlyDictionary<string, string>? remapExports = null)
    {
        image = ElfImage.FromFileBytes(withUnwindInfo ? s_WithUnwindInfo : s_WithoutUnwindInfo);
        return new Arm64Il2CppLocator(image, SyntheticElf.Exports(remap: remapExports), TestContext.Progress.WriteLine);
    }

    [Test]
    public void FunctionTable_HasExactBoundsForEveryFunction_IncludingFourByteThunks()
    {
        using var image = ElfImage.FromFileBytes(s_WithUnwindInfo);
        var table = EhFrameFunctionTable.TryCreate(image);

        Assert.That(table, Is.Not.Null);
        Assert.That(table!.Count, Is.EqualTo(Functions.Length));
        foreach (var function in Functions)
        {
            // Look the function up through its last instruction to make sure the range is honoured.
            Assert.That(table.TryFindFunction(function.Address + function.Size - 4, out var start, out var size), Is.True, function.Name);
            Assert.That(start, Is.EqualTo(function.Address), function.Name);
            Assert.That(size, Is.EqualTo(function.Size), function.Name);
        }

        Assert.That(table.TryFindFunction(DataAddress, out _, out _), Is.False);
    }

    [Test]
    public void FunctionTable_IsAbsentWithoutPtGnuEhFrame()
    {
        using var image = ElfImage.FromFileBytes(s_WithoutUnwindInfo);
        Assert.That(EhFrameFunctionTable.TryCreate(image), Is.Null);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void FindsClassFromIl2CppType(bool withUnwindInfo)
    {
        var locator = CreateLocator(withUnwindInfo, out var image);
        using (image)
            Assert.That(locator.FindClassFromIl2CppType(), Is.EqualTo(AddressOf("Class_FromIl2CppType")));
    }

    [Test]
    public void FindsClassFromIl2CppType_WhenTheConstantIsMaterialisedWithOrr()
    {
        // Older NDKs emit "orr w1, wzr, #1" for "mov w1, #1"
        var remap = new Dictionary<string, string> { ["il2cpp_class_from_il2cpp_type"] = "il2cpp_class_from_il2cpp_type_old_ndk" };
        var locator = CreateLocator(true, out var image, remap);
        using (image)
            Assert.That(locator.FindClassFromIl2CppType(), Is.EqualTo(AddressOf("Class_FromIl2CppType")));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void FindsImageClassFromName_ThroughTheFallThroughThunk(bool withUnwindInfo)
    {
        var locator = CreateLocator(withUnwindInfo, out var image);
        using (image)
            Assert.That(locator.FindClassFromName(), Is.EqualTo(AddressOf("Image_ClassFromName")));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void FindsGetTypeInfoFromTypeDefinitionIndex(bool withUnwindInfo)
    {
        var locator = CreateLocator(withUnwindInfo, out var image);
        using (image)
        {
            Assert.That(locator.FindGetTypeInfoFromTypeDefinitionIndex(),
                Is.EqualTo(AddressOf("GlobalMetadata_GetTypeInfoFromTypeDefinitionIndex")));
        }
    }

    [Test]
    public void FingerprintScan_IgnoresTheTwoArgumentLookalike()
    {
        var locator = CreateLocator(true, out var image);
        using (image)
        {
            Assert.That(locator.ScanForGetTypeInfoFromTypeDefinitionIndex(),
                Is.EqualTo(AddressOf("GlobalMetadata_GetTypeInfoFromTypeDefinitionIndex")));
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    public void FindsInnermostGetFieldDefaultValue(bool withUnwindInfo)
    {
        var locator = CreateLocator(withUnwindInfo, out var image);
        using (image)
            Assert.That(locator.FindClassGetFieldDefaultValue(), Is.EqualTo(AddressOf("GlobalMetadata_GetFieldDefaultValue")));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void FindsClassInit_NotTheSetupFieldsLookalike(bool withUnwindInfo)
    {
        var locator = CreateLocator(withUnwindInfo, out var image);
        using (image)
            Assert.That(locator.FindClassInit(), Is.EqualTo(AddressOf("Class_Init")));
    }

    [TestCase("Class_FromName")]
    [TestCase("MetadataCache_GetTypeInfoFromHandle")]
    [TestCase("MetadataCache_GetFieldDefaultValue")]
    [TestCase("Field_StaticGetValue")]
    [TestCase("il2cpp_class_from_name")]
    public void RefusesToHookThunks(string name)
    {
        var locator = CreateLocator(true, out var image);
        using (image)
        {
            Assert.That(locator.IsSafeToHook(AddressOf(name), out var reason), Is.False);
            Assert.That(reason, Does.Contain("bytes long"));
        }
    }

    [TestCase("Image_ClassFromName")]
    [TestCase("Class_FromIl2CppType")]
    [TestCase("GlobalMetadata_GetTypeInfoFromTypeDefinitionIndex")]
    [TestCase("GlobalMetadata_GetFieldDefaultValue")]
    public void AllowsHookingRealFunctions(string name)
    {
        var locator = CreateLocator(true, out var image);
        using (image)
            Assert.That(locator.IsSafeToHook(AddressOf(name), out var reason), Is.True, reason);
    }

    [TestCase("Class_FromName")]
    [TestCase("MetadataCache_GetTypeInfoFromHandle")]
    [TestCase("Field_StaticGetValue")]
    public void AllowsThunksWhenTheProviderCanPatchFourBytes(string name)
    {
        using var image = ElfImage.FromFileBytes(s_WithUnwindInfo);
        var locator = new Arm64Il2CppLocator(image, SyntheticElf.Exports(), minimumPatchSize: 4);

        Assert.That(locator.IsSafeToHook(AddressOf(name), out var reason), Is.True, reason);
    }

    [TestCase(16)]
    [TestCase(4)]
    public void RefusesFunctionsThatLoopBackToTheirEntry(int minimumPatchSize)
    {
        using var image = ElfImage.FromFileBytes(s_WithUnwindInfo);
        var locator = new Arm64Il2CppLocator(image, SyntheticElf.Exports(), minimumPatchSize: minimumPatchSize);

        Assert.That(locator.IsSafeToHook(AddressOf("Loop_ToEntry"), out var reason), Is.False);
        Assert.That(reason, Does.Contain("back to the start"));
    }

    [Test]
    public void RefusesToHookTheMiddleOfAFunction()
    {
        var locator = CreateLocator(true, out var image);
        using (image)
        {
            Assert.That(locator.IsSafeToHook(AddressOf("Image_ClassFromName") + 8, out var reason), Is.False);
            Assert.That(reason, Does.Contain("not at its start"));
        }
    }

    [Test]
    public void FollowForwarders_StopsWhenArgumentsChange()
    {
        var locator = CreateLocator(true, out var image);
        using (image)
        {
            // "mov x0, x1; b ..." passes a different first argument, so it isn't a transparent forwarder
            Assert.That(locator.FollowForwarders(AddressOf("MetadataCache_Other"), 1), Is.EqualTo(AddressOf("MetadataCache_Other")));
            Assert.That(locator.FollowForwarders(AddressOf("Class_GetFieldDefaultValue"), 2),
                Is.EqualTo(AddressOf("GlobalMetadata_GetFieldDefaultValue")));
        }
    }

    [Test]
    public void WorksOnAnImageMappedLikeTheDynamicLoaderDoes()
    {
        using var image = SyntheticElf.MapLikeLoader(s_WithUnwindInfo, out var mapping);
        using (mapping)
        {
            var bias = image.LoadBias;
            Assert.That(bias, Is.EqualTo((ulong)mapping.Base));
            var locator = new Arm64Il2CppLocator(image, SyntheticElf.Exports(bias), TestContext.Progress.WriteLine);

            Assert.Multiple(() =>
            {
                Assert.That(locator.FunctionTable, Is.Not.Null);
                Assert.That(locator.FindClassFromIl2CppType() - bias, Is.EqualTo(AddressOf("Class_FromIl2CppType")));
                Assert.That(locator.FindClassFromName() - bias, Is.EqualTo(AddressOf("Image_ClassFromName")));
                Assert.That(locator.FindGetTypeInfoFromTypeDefinitionIndex() - bias,
                    Is.EqualTo(AddressOf("GlobalMetadata_GetTypeInfoFromTypeDefinitionIndex")));
                Assert.That(locator.FindClassGetFieldDefaultValue() - bias, Is.EqualTo(AddressOf("GlobalMetadata_GetFieldDefaultValue")));
                Assert.That(locator.FindClassInit() - bias, Is.EqualTo(AddressOf("Class_Init")));
            });
        }
    }
}
