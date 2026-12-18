using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime.Injection.NativeAnalysis;

namespace Il2CppInterop.Runtime.Tests.NativeAnalysis;

/// <summary>
/// Builds a minimal AArch64 ELF64 shared object around <see cref="SyntheticIl2Cpp"/>: one PT_LOAD segment holding
/// the code and data, and (optionally) a PT_GNU_EH_FRAME segment with an <c>.eh_frame_hdr</c> search table and a
/// <c>.eh_frame</c> with one CIE plus one FDE per function, laid out the way lld emits them.
/// </summary>
internal static class SyntheticElf
{
    private const int EhFrameHdrOffset = 0x12000;

    public static byte[] Build(bool withUnwindInfo = true)
    {
        var functions = SyntheticIl2Cpp.Functions.OrderBy(f => f.Address).ToArray();
        var image = new byte[0x14000];

        // Code
        foreach (var function in functions)
        {
            for (var i = 0; i < function.Code.Length; i++)
                BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan((int)function.Address + i * 4), function.Code[i]);
        }

        // Data: a few non-zero pointers so the image doesn't look empty to the analysis
        for (var i = 0; i < 8; i++)
            BinaryPrimitives.WriteUInt64LittleEndian(image.AsSpan((int)SyntheticIl2Cpp.DataAddress + i * 8), 0x20000UL + (ulong)i * 0x100);

        var ehFrameSize = 0;
        if (withUnwindInfo)
            ehFrameSize = WriteUnwindInfo(image, functions);

        // ELF header
        var h = image.AsSpan();
        h[0] = 0x7F; h[1] = (byte)'E'; h[2] = (byte)'L'; h[3] = (byte)'F';
        h[4] = 2; // ELFCLASS64
        h[5] = 1; // little endian
        h[6] = 1; // EV_CURRENT
        BinaryPrimitives.WriteUInt16LittleEndian(h[0x10..], 3); // ET_DYN
        BinaryPrimitives.WriteUInt16LittleEndian(h[0x12..], 0xB7); // EM_AARCH64
        BinaryPrimitives.WriteUInt32LittleEndian(h[0x14..], 1);
        BinaryPrimitives.WriteUInt64LittleEndian(h[0x20..], 0x40); // e_phoff
        BinaryPrimitives.WriteUInt16LittleEndian(h[0x34..], 0x40); // e_ehsize
        BinaryPrimitives.WriteUInt16LittleEndian(h[0x36..], 56); // e_phentsize
        BinaryPrimitives.WriteUInt16LittleEndian(h[0x38..], (ushort)(withUnwindInfo ? 2 : 1)); // e_phnum

        // PT_LOAD covering the whole file, R+X
        WriteProgramHeader(h[0x40..], type: 1, flags: 5, offset: 0, size: (ulong)image.Length, align: 0x1000);
        if (withUnwindInfo)
            WriteProgramHeader(h[0x78..], type: 0x6474E550, flags: 4, offset: EhFrameHdrOffset, size: (ulong)ehFrameSize, align: 4);

        return image;
    }

    private static void WriteProgramHeader(Span<byte> ph, uint type, uint flags, ulong offset, ulong size, ulong align)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(ph, type);
        BinaryPrimitives.WriteUInt32LittleEndian(ph[4..], flags);
        BinaryPrimitives.WriteUInt64LittleEndian(ph[0x08..], offset); // p_offset
        BinaryPrimitives.WriteUInt64LittleEndian(ph[0x10..], offset); // p_vaddr (identity layout)
        BinaryPrimitives.WriteUInt64LittleEndian(ph[0x18..], offset); // p_paddr
        BinaryPrimitives.WriteUInt64LittleEndian(ph[0x20..], size); // p_filesz
        BinaryPrimitives.WriteUInt64LittleEndian(ph[0x28..], size); // p_memsz
        BinaryPrimitives.WriteUInt64LittleEndian(ph[0x30..], align);
    }

    /// <summary>Writes .eh_frame_hdr at <see cref="EhFrameHdrOffset"/> followed by .eh_frame; returns the size of .eh_frame_hdr.</summary>
    private static int WriteUnwindInfo(byte[] image, SyntheticFunction[] functions)
    {
        var hdr = EhFrameHdrOffset;
        var hdrSize = 12 + functions.Length * 8;
        var ehFrame = (hdr + hdrSize + 7) & ~7;

        // CIE: version 1, augmentation "zR", code align 4, data align -8, return address x30, FDE encoding pcrel|sdata4
        var cie = ehFrame;
        var cieBody = new byte[] { 0, 0, 0, 0, 1, (byte)'z', (byte)'R', 0, 4, 0x78, 30, 1, 0x1B, 0, 0, 0 };
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(cie), (uint)cieBody.Length);
        cieBody.CopyTo(image, cie + 4);
        var cursor = cie + 4 + cieBody.Length;

        var fdes = new List<(ulong Start, int Fde)>();
        foreach (var function in functions)
        {
            var fde = cursor;
            // length, CIE pointer, pc_begin (pcrel sdata4), pc_range (sdata4), augmentation length 0, padding
            BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(fde), 16);
            BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(fde + 4), fde + 4 - cie);
            BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(fde + 8), (int)((long)function.Address - (fde + 8)));
            BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(fde + 12), (int)function.Size);
            image[fde + 16] = 0;
            fdes.Add((function.Address, fde));
            cursor += 20;
        }

        // .eh_frame_hdr: version, eh_frame_ptr enc (pcrel|sdata4), fde_count enc (udata4), table enc (datarel|sdata4)
        image[hdr] = 1;
        image[hdr + 1] = 0x1B;
        image[hdr + 2] = 0x03;
        image[hdr + 3] = 0x3B;
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(hdr + 4), ehFrame - (hdr + 4));
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(hdr + 8), (uint)fdes.Count);
        for (var i = 0; i < fdes.Count; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(hdr + 12 + i * 8), (int)((long)fdes[i].Start - hdr));
            BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(hdr + 16 + i * 8), fdes[i].Fde - hdr);
        }

        return hdrSize;
    }

    /// <summary>Export resolver over the synthetic program, optionally remapping export names.</summary>
    public static Func<string, ulong> Exports(ulong loadBias = 0, IReadOnlyDictionary<string, string>? remap = null) => name =>
    {
        if (remap != null && remap.TryGetValue(name, out var replacement))
            name = replacement;
        var function = SyntheticIl2Cpp.Functions.FirstOrDefault(f => f.IsExport && f.Name == name);
        return function == null ? 0 : function.Address + loadBias;
    };

    /// <summary>
    /// Maps the image into native memory the way the dynamic loader would (at a non-zero load bias) and returns a view
    /// created through <see cref="ElfImage.FromLoadedModule"/>. The memory is freed when <paramref name="mapping"/> is disposed.
    /// </summary>
    public static unsafe ElfImage MapLikeLoader(byte[] file, out NativeMapping mapping)
    {
        mapping = new NativeMapping(file.Length);
        file.CopyTo(new Span<byte>((void*)mapping.Base, file.Length));
        return ElfImage.FromLoadedModule(mapping.Base);
    }

    internal sealed unsafe class NativeMapping : IDisposable
    {
        private readonly void* _allocation;

        public NativeMapping(int size)
        {
            _allocation = NativeMemory.AllocZeroed((nuint)size + 0x1000);
            Base = (IntPtr)(((ulong)_allocation + 0xFFF) & ~0xFFFUL);
        }

        public IntPtr Base { get; }

        public void Dispose() => NativeMemory.Free(_allocation);
    }
}
