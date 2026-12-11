// Compiled by MSBuild's RoslynCodeTaskFactory at build time (EqualizerShim.targets), not part of the app.
//
// Writes SonglessEq.dll, the equalizer's activation shim: a 1.5 KB native DLL, no imports, no entry point, made of
// two exports. MediaPlayer.AddAudioEffect activates its effect by class name through WinRT (RoActivateInstance), which
// in an unpackaged app finds the class through the <activatableClass> entry in app.manifest, loads the DLL that entry
// names and calls its DllGetActivationFactory. This DLL's DllGetActivationFactory returns whatever pointer is stored in
// its exported data word SonglessEqFactory (S_OK), or REGDB_E_CLASSNOTREG while it is zero. At launch the app stores
// its own activation factory there (Services/EqualizerEffect.cs), so the effect itself is C# in the app's own runtime.
// Hand-assembled because no C compiler is needed then: x64 and ARM64, each a handful of instructions, all
// PC-relative, so the image needs no relocations (it carries an empty relocation block so the loader may move it).
using System;
using System.IO;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

public sealed class WriteEqualizerShim : Task
{
    [Required] public string OutputFile { get; set; } = "";
    /// <summary>x64 or arm64.</summary>
    [Required] public string Architecture { get; set; } = "";

    public override bool Execute()
    {
        var arm64 = Architecture.Equals("arm64", StringComparison.OrdinalIgnoreCase);
        if (!arm64 && !Architecture.Equals("x64", StringComparison.OrdinalIgnoreCase))
        {
            Log.LogWarning($"SonglessEq.dll: no shim for {Architecture}; the equalizer will be unavailable.");
            return true;
        }
        var bytes = Build(arm64);
        Directory.CreateDirectory(Path.GetDirectoryName(OutputFile)!);
        if (!File.Exists(OutputFile) || !Same(File.ReadAllBytes(OutputFile), bytes)) File.WriteAllBytes(OutputFile, bytes);
        return true;
    }

    private static bool Same(byte[] a, byte[] b)
    {
        if (a.Length != b.Length) return false;
        for (var i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }

    private const int TextRva = 0x1000, DataRva = 0x2000, TextRaw = 0x200, DataRaw = 0x400, ExportOffset = 0x100;
    private const int Coff = 0x44, Optional = 0x58, Directories = Optional + 112, Sections = Optional + 240;

    public static byte[] Build(bool arm64)
    {
        var b = new byte[0x600];

        // DOS header: just "MZ" and where the PE header is.
        b[0] = (byte)'M';
        b[1] = (byte)'Z';
        W32(b, 0x3C, 0x40);
        // PE signature and COFF header: machine, two sections, a DLL.
        Ascii(b, 0x40, "PE");
        W16(b, Coff, arm64 ? 0xAA64 : 0x8664);
        W16(b, Coff + 2, 2);
        W16(b, Coff + 16, 240); // SizeOfOptionalHeader
        W16(b, Coff + 18, 0x2022); // EXECUTABLE_IMAGE | LARGE_ADDRESS_AWARE | DLL

        // Optional header (PE32+).
        W16(b, Optional, 0x20B);
        b[Optional + 2] = 14; // linker version
        W32(b, Optional + 4, 0x200); // SizeOfCode
        W32(b, Optional + 8, 0x200); // SizeOfInitializedData
        W32(b, Optional + 20, TextRva); // BaseOfCode; AddressOfEntryPoint stays 0
        W64(b, Optional + 24, 0x180000000); // ImageBase
        W32(b, Optional + 32, 0x1000); // SectionAlignment
        W32(b, Optional + 36, 0x200); // FileAlignment
        W16(b, Optional + 40, 10); // OS version 10.0
        W16(b, Optional + 48, 10); // subsystem version 10.0
        W32(b, Optional + 56, 0x3000); // SizeOfImage
        W32(b, Optional + 60, 0x200); // SizeOfHeaders
        W16(b, Optional + 68, 2); // Windows GUI
        W16(b, Optional + 70, 0x0160); // HIGH_ENTROPY_VA | DYNAMIC_BASE | NX_COMPAT
        W64(b, Optional + 72, 0x100000); // stack reserve
        W64(b, Optional + 80, 0x1000); // stack commit
        W64(b, Optional + 88, 0x100000); // heap reserve
        W64(b, Optional + 96, 0x1000); // heap commit
        W32(b, Optional + 108, 16); // NumberOfRvaAndSizes

        // .text: DllGetActivationFactory(HSTRING classId, IActivationFactory** factory) at its start.
        if (arm64)
        {
            uint[] code =
            {
                0x58008008, // ldr  x8, SonglessEqFactory   (PC-relative literal: 0x2000 - 0x1000)
                0xB4000088, // cbz  x8, none
                0xF9000028, // str  x8, [x1]
                0x52800000, // mov  w0, #0                  (S_OK)
                0xD65F03C0, // ret
                0xF900003F, // none: str xzr, [x1]
                0x52802A80, // mov  w0, #0x0154
                0x72B00080, // movk w0, #0x8004, lsl #16    (REGDB_E_CLASSNOTREG)
                0xD65F03C0, // ret
            };
            for (var i = 0; i < code.Length; i++) W32(b, TextRaw + i * 4, unchecked((int)code[i]));
        }
        else
        {
            byte[] code =
            {
                0x48, 0x8B, 0x05, 0xF9, 0x0F, 0x00, 0x00, // mov  rax, [rip + 0xFF9]   (SonglessEqFactory at 0x2000)
                0x48, 0x85, 0xC0,                         // test rax, rax
                0x74, 0x06,                               // jz   none
                0x48, 0x89, 0x02,                         // mov  [rdx], rax
                0x31, 0xC0,                               // xor  eax, eax             (S_OK)
                0xC3,                                     // ret
                0x48, 0xC7, 0x02, 0x00, 0x00, 0x00, 0x00, // none: mov qword [rdx], 0
                0xB8, 0x54, 0x01, 0x04, 0x80,             // mov  eax, 0x80040154      (REGDB_E_CLASSNOTREG)
                0xC3,                                     // ret
            };
            Array.Copy(code, 0, b, TextRaw, code.Length);
        }

        // The export directory (in .text, after the code): the function, and the data word in .data. Offsets below
        // are from the start of .text.
        string[] names = { "DllGetActivationFactory", "SonglessEqFactory" }; // sorted, as the loader's lookup wants
        int[] targets = { TextRva, DataRva };
        var functions = ExportOffset + 40;
        var namePointers = functions + 4 * names.Length;
        var ordinals = namePointers + 4 * names.Length;
        var cursor = ordinals + 2 * names.Length;
        var dllName = cursor;
        cursor += Ascii(b, TextRaw + cursor, "SonglessEq.dll");
        var export = TextRaw + ExportOffset;
        W32(b, export + 12, TextRva + dllName);
        W32(b, export + 16, 1); // ordinal base
        W32(b, export + 20, names.Length);
        W32(b, export + 24, names.Length);
        W32(b, export + 28, TextRva + functions);
        W32(b, export + 32, TextRva + namePointers);
        W32(b, export + 36, TextRva + ordinals);
        for (var i = 0; i < names.Length; i++)
        {
            W32(b, TextRaw + functions + 4 * i, targets[i]);
            W32(b, TextRaw + namePointers + 4 * i, TextRva + cursor);
            W16(b, TextRaw + ordinals + 2 * i, i);
            cursor += Ascii(b, TextRaw + cursor, names[i]);
        }
        W32(b, Directories, TextRva + ExportOffset);
        W32(b, Directories + 4, cursor - ExportOffset);
        // Base relocations: one block of two IMAGE_REL_BASED_ABSOLUTE entries, which change nothing.
        var relocations = (cursor + 3) & ~3;
        W32(b, TextRaw + relocations, TextRva);
        W32(b, TextRaw + relocations + 4, 12);
        W32(b, Directories + 5 * 8, TextRva + relocations);
        W32(b, Directories + 5 * 8 + 4, 12);

        // Section headers: .text (code, read + execute) and .data (the factory word, read + write).
        Section(b, Sections, ".text", relocations + 12, TextRva, TextRaw, 0x60000020);
        Section(b, Sections + 40, ".data", 8, DataRva, DataRaw, unchecked((int)0xC0000040));
        return b;
    }

    private static void Section(byte[] b, int at, string name, int virtualSize, int rva, int raw, int characteristics)
    {
        Ascii(b, at, name);
        W32(b, at + 8, virtualSize);
        W32(b, at + 12, rva);
        W32(b, at + 16, 0x200);
        W32(b, at + 20, raw);
        W32(b, at + 36, characteristics);
    }

    private static int Ascii(byte[] b, int at, string text)
    {
        for (var i = 0; i < text.Length; i++) b[at + i] = (byte)text[i];
        b[at + text.Length] = 0;
        return text.Length + 1;
    }

    private static void W16(byte[] b, int at, int value)
    {
        b[at] = (byte)value;
        b[at + 1] = (byte)(value >> 8);
    }

    private static void W32(byte[] b, int at, int value)
    {
        W16(b, at, value);
        W16(b, at + 2, value >> 16);
    }

    private static void W64(byte[] b, int at, long value)
    {
        W32(b, at, (int)value);
        W32(b, at + 4, (int)(value >> 32));
    }
}
