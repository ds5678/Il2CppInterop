using Il2CppInterop.Runtime.Injection.NativeAnalysis;
using static Il2CppInterop.Runtime.Tests.NativeAnalysis.SyntheticIl2Cpp;

namespace Il2CppInterop.Runtime.Tests.NativeAnalysis;

public class Arm64FunctionTests
{
    private static readonly byte[] s_Elf = SyntheticElf.Build();

    private static Arm64Function Analyze(string name)
    {
        var function = Get(name);
        using var image = ElfImage.FromFileBytes(s_Elf);
        return Arm64Function.Analyze(image, function.Address, function.Size);
    }

    [Test]
    public void TracksConstantsAndArgumentsAtTailCalls()
    {
        var function = Analyze("il2cpp_class_from_il2cpp_type");
        var exit = function.Exits.Single();

        Assert.That(exit.Kind, Is.EqualTo(Arm64ExitKind.TailCall));
        Assert.That(exit.Target, Is.EqualTo(AddressOf("Class_FromIl2CppType")));
        Assert.That(exit.Registers[0].IsArgument(0), Is.True);
        Assert.That(exit.Registers[1].IsConstant(1), Is.True);
    }

    [Test]
    public void DistinguishesZeroRegisterFromStackPointer()
    {
        // "mov x2, xzr" and "add x1, sp, #8" both name register 31
        var staticGetValue = Analyze("Field_StaticGetValue").Exits.Single();
        Assert.That(staticGetValue.Registers[2].IsConstant(0), Is.True);

        var call = Analyze("Field_GetDefaultFieldValue").Exits.First(e => e.Kind == Arm64ExitKind.Call);
        Assert.That(call.Registers[0].IsArgument(0), Is.True);
        Assert.That(call.Registers[1].IsStackAddress, Is.True);
        Assert.That(call.Registers[1].Value, Is.EqualTo(-0x20 + 8));
    }

    [Test]
    public void LocalBranchesAreNotTreatedAsCalls()
    {
        var function = Analyze("Field_StaticGetValueInternal");

        Assert.That(function.Exits.Select(e => e.Kind), Is.EquivalentTo(new[]
        {
            Arm64ExitKind.Call, // Class::SetupFields
            Arm64ExitKind.Return,
            Arm64ExitKind.TailCall, // Field::GetDefaultFieldValue on the literal path
        }));
        var tail = function.Exits.Single(e => e.Kind == Arm64ExitKind.TailCall);
        Assert.That(tail.Target, Is.EqualTo(AddressOf("Field_GetDefaultFieldValue")));
        Assert.That(tail.ForwardsArguments(2), Is.True, "x0/x1 are restored from callee-saved registers before the tail call");
    }

    [Test]
    public void TracksLoadsThroughArgumentPointers()
    {
        var function = Analyze("Field_StaticGetValueInternal");
        var tbnz = function.Instructions.Select((ins, index) => (ins, index)).Single(x => x.ins.Mnemonic == Disarm.Arm64Mnemonic.TBNZ);
        var tested = function.ValueOf(tbnz.index, tbnz.ins.Op0Reg);

        // ldrb w8, [[x0 + 8] + 8]  ==  field->type->attrs (low byte)
        Assert.That(tested.IsLoadFrom(type => type.IsLoadFrom(field => field.IsArgument(0), 8), 8), Is.True, tested.ToString());
    }

    [Test]
    public void SeesThatACallResultIsReturnedEvenWhenAnotherPathReturnsNull()
    {
        var function = Analyze("Image_ClassFromName");
        var call = function.Exits.Single(e => e.Kind == Arm64ExitKind.Call);

        Assert.That(call.Target, Is.EqualTo(AddressOf("MetadataCache_GetTypeInfoFromHandle")));
        Assert.That(function.CallResultReachesReturn(call.InstructionIndex), Is.True);
        // The merged state at the ret is unknown, because one path returns NULL
        Assert.That(function.Exits.Single(e => e.Kind == Arm64ExitKind.Return).Registers[0].Kind, Is.EqualTo(SymbolicValueKind.Unknown));
    }

    [Test]
    public void ResolvesAdrpPagesToAbsoluteAddresses()
    {
        var function = Analyze("GlobalMetadata_GetTypeInfoFromTypeDefinitionIndex");
        var load = function.Instructions.Select((ins, index) => (ins, index))
            .Single(x => x.ins.Mnemonic == Disarm.Arm64Mnemonic.LDR && x.ins.MemAddendReg != Disarm.InternalDisassembly.Arm64Register.INVALID &&
                         x.ins.Op0Reg == Disarm.InternalDisassembly.Arm64Register.X0);
        var table = function.ValueOf(load.index, load.ins.MemBase);

        Assert.That(table.Kind, Is.EqualTo(SymbolicValueKind.Load));
        Assert.That(table.Base!.Kind, Is.EqualTo(SymbolicValueKind.GlobalAddress));
        Assert.That((ulong)(table.Base.Value + table.Value), Is.EqualTo(DataAddress + 0x10));
    }
}
