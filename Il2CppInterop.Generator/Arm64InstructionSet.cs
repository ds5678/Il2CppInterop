using Cpp2IL.Core;
using Cpp2IL.Core.InstructionSets;
using Cpp2IL.Core.Model.Contexts;
using Cpp2IL.Core.Utils;
using Disarm;
using Disarm.InternalDisassembly;

namespace Il2CppInterop.Generator;

/// <summary>
/// <see cref="NewArmV8InstructionSet"/>, but the body of the last known function stays inside its segment.
/// </summary>
internal sealed class Arm64InstructionSet : NewArmV8InstructionSet
{
    public override BinarySlice GetRawBytesForMethod(MethodAnalysisContext context, bool isAttributeGenerator)
    {
        var binary = context.AppContext.Binary;
        var start = context.UnderlyingPointer;
        if (MiscUtils.GetAddressOfNextFunctionStart(start, binary) != 0)
            return base.GetRawBytesForMethod(context, isAttributeGenerator);

        // Like Cpp2IL: up to the first b or invalid instruction, but stop at the end of the segment.
        var content = binary.GetRawBinaryContent();
        var rawStart = binary.MapVirtualAddressToRaw(start);
        var length = 0;
        while (binary.TryMapVirtualAddressToRaw(start + (ulong)length, out var raw) && raw == rawStart + length && raw + 4 <= content.Length)
        {
            var mnemonic = Arm64Mnemonic.INVALID;
            foreach (var instruction in Disassembler.Disassemble(content.Slice((int)raw, 4), start + (ulong)length, Disassembler.Options.IgnoreErrors))
                mnemonic = instruction.Mnemonic;

            if (mnemonic is Arm64Mnemonic.INVALID or Arm64Mnemonic.UDF)
                break;
            length += 4;
            if (mnemonic is Arm64Mnemonic.B)
                break;
        }

        return new BinarySlice(binary, (int)rawStart, length);
    }
}
