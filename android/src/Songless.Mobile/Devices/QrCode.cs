using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Songless.Mobile.Devices;

/// <summary>
/// Makes a QR code (ISO/IEC 18004) of a link: bytes as UTF-8, error correction level M as on the iPhone, up to version 25,
/// about a thousand characters. Pairing and party links have a hundred or two, so nothing more is needed.
/// </summary>
public sealed class QrCode
{
    // Level M, by version.
    private static readonly int[] EccPerBlock = [0, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26, 30, 22, 22, 24, 24, 28, 28, 26, 26, 26, 26, 28, 28, 28, 28];
    private static readonly int[] Blocks = [0, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5, 5, 8, 9, 9, 10, 10, 11, 13, 14, 16, 17, 17, 18, 20, 21];

    private readonly int _version;
    private readonly bool[,] _dark, _fixed;

    public int Size { get; }
    public bool this[int x, int y] => _dark[x, y];

    /// <summary>Null when the text is too long.</summary>
    public static QrCode? Of(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        for (var version = 1; version < Blocks.Length; version++)
        {
            var room = Codewords(version) - EccPerBlock[version] * Blocks[version];
            if (4 + (version < 10 ? 8 : 16) + bytes.Length * 8 <= room * 8) return new QrCode(version, room, bytes);
        }
        return null;
    }

    /// <summary>How many bytes a version holds, data and correction together.</summary>
    private static int Codewords(int version)
    {
        var modules = (16 * version + 128) * version + 64;
        if (version >= 2)
        {
            var marks = version / 7 + 2;
            modules -= (25 * marks - 10) * marks - 55;
            if (version >= 7) modules -= 36;
        }
        return modules / 8;
    }

    private QrCode(int version, int room, byte[] text)
    {
        _version = version;
        Size = version * 4 + 17;
        _dark = new bool[Size, Size];
        _fixed = new bool[Size, Size];
        DrawFixed();
        Place(Corrected(Data(room, text)));
        var best = 0;
        var least = int.MaxValue;
        for (var mask = 0; mask < 8; mask++)
        {
            Mask(mask);
            DrawFormat(mask);
            if (Penalty() is var penalty && penalty < least) (best, least) = (mask, penalty);
            Mask(mask);
        }
        Mask(best);
        DrawFormat(best);
    }

    private byte[] Data(int room, byte[] text)
    {
        var bits = new List<bool>(room * 8);
        void Add(int value, int count)
        {
            for (var i = count - 1; i >= 0; i--) bits.Add((value >> i & 1) != 0);
        }
        Add(4, 4);
        Add(text.Length, _version < 10 ? 8 : 16);
        foreach (var b in text) Add(b, 8);
        Add(0, Math.Min(4, room * 8 - bits.Count));
        Add(0, (8 - bits.Count % 8) % 8);
        for (var filler = 0xEC; bits.Count < room * 8; filler ^= 0xEC ^ 0x11) Add(filler, 8);
        var data = new byte[room];
        for (var i = 0; i < bits.Count; i++)
            if (bits[i]) data[i >> 3] |= (byte)(0x80 >> (i & 7));
        return data;
    }

    /// <summary>The data in blocks, each with its correction, one byte of each in turn.</summary>
    private byte[] Corrected(byte[] data)
    {
        int blocks = Blocks[_version], ecc = EccPerBlock[_version], all = Codewords(_version);
        var shorter = blocks - all % blocks;
        var length = all / blocks - ecc;
        var divisor = Divisor(ecc);
        var parts = new List<(byte[] Data, byte[] Ecc)>();
        for (int i = 0, at = 0; i < blocks; i++)
        {
            var part = data[at..(at += length + (i < shorter ? 0 : 1))];
            parts.Add((part, Remainder(part, divisor)));
        }
        var result = new List<byte>(all);
        for (var i = 0; i <= length; i++)
            foreach (var part in parts)
                if (i < part.Data.Length) result.Add(part.Data[i]);
        for (var i = 0; i < ecc; i++)
            foreach (var part in parts) result.Add(part.Ecc[i]);
        return [.. result];
    }

    // Reed-Solomon over GF(2^8) with 0x11D.
    private static byte Times(int a, int b)
    {
        var z = 0;
        for (var i = 7; i >= 0; i--)
        {
            z = z << 1 ^ (z >> 7) * 0x11D;
            z ^= (b >> i & 1) * a;
        }
        return (byte)z;
    }

    private static byte[] Divisor(int degree)
    {
        var result = new byte[degree];
        result[^1] = 1;
        var root = 1;
        for (var i = 0; i < degree; i++)
        {
            for (var j = 0; j < degree; j++)
            {
                result[j] = Times(result[j], root);
                if (j + 1 < degree) result[j] ^= result[j + 1];
            }
            root = Times(root, 2);
        }
        return result;
    }

    private static byte[] Remainder(byte[] data, byte[] divisor)
    {
        var result = new byte[divisor.Length];
        foreach (var b in data)
        {
            var factor = b ^ result[0];
            Array.Copy(result, 1, result, 0, result.Length - 1);
            result[^1] = 0;
            for (var i = 0; i < result.Length; i++) result[i] ^= Times(divisor[i], factor);
        }
        return result;
    }

    // MARK: Drawing

    private void Set(int x, int y, bool dark)
    {
        _dark[x, y] = dark;
        _fixed[x, y] = true;
    }

    private void DrawFixed()
    {
        for (var i = 0; i < Size; i++)
        {
            Set(6, i, i % 2 == 0);
            Set(i, 6, i % 2 == 0);
        }
        foreach (var (cx, cy) in ((int, int)[])[(3, 3), (Size - 4, 3), (3, Size - 4)])
            for (var dy = -4; dy <= 4; dy++)
                for (var dx = -4; dx <= 4; dx++)
                {
                    int x = cx + dx, y = cy + dy, ring = Math.Max(Math.Abs(dx), Math.Abs(dy));
                    if (x >= 0 && x < Size && y >= 0 && y < Size) Set(x, y, ring is not (2 or 4));
                }
        var marks = Marks();
        for (var i = 0; i < marks.Length; i++)
            for (var j = 0; j < marks.Length; j++)
            {
                if (i == 0 && j == 0 || i == 0 && j == marks.Length - 1 || i == marks.Length - 1 && j == 0) continue;
                for (var dy = -2; dy <= 2; dy++)
                    for (var dx = -2; dx <= 2; dx++) Set(marks[i] + dx, marks[j] + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
            }
        DrawFormat(0);
        if (_version < 7) return;
        var rest = _version;
        for (var i = 0; i < 12; i++) rest = rest << 1 ^ (rest >> 11) * 0x1F25;
        var bits = _version << 12 | rest;
        for (var i = 0; i < 18; i++)
        {
            int a = Size - 11 + i % 3, b = i / 3;
            Set(a, b, (bits >> i & 1) != 0);
            Set(b, a, (bits >> i & 1) != 0);
        }
    }

    /// <summary>Where the small squares stand.</summary>
    private int[] Marks()
    {
        if (_version == 1) return [];
        var count = _version / 7 + 2;
        var step = (_version * 8 + count * 3 + 5) / (count * 4 - 4) * 2;
        var result = new int[count];
        result[0] = 6;
        for (int i = count - 1, at = Size - 7; i >= 1; i--, at -= step) result[i] = at;
        return result;
    }

    private void DrawFormat(int mask)
    {
        // Level M is 00.
        var rest = mask;
        for (var i = 0; i < 10; i++) rest = rest << 1 ^ (rest >> 9) * 0x537;
        var bits = (mask << 10 | rest) ^ 0x5412;
        bool Bit(int i) => (bits >> i & 1) != 0;
        for (var i = 0; i <= 5; i++) Set(8, i, Bit(i));
        Set(8, 7, Bit(6));
        Set(8, 8, Bit(7));
        Set(7, 8, Bit(8));
        for (var i = 9; i < 15; i++) Set(14 - i, 8, Bit(i));
        for (var i = 0; i < 8; i++) Set(Size - 1 - i, 8, Bit(i));
        for (var i = 8; i < 15; i++) Set(8, Size - 15 + i, Bit(i));
        Set(8, Size - 8, true);
    }

    private void Place(byte[] data)
    {
        var i = 0;
        for (var right = Size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (var along = 0; along < Size; along++)
                for (var j = 0; j < 2; j++)
                {
                    int x = right - j, y = (right + 1 & 2) == 0 ? Size - 1 - along : along;
                    if (_fixed[x, y] || i >= data.Length * 8) continue;
                    _dark[x, y] = (data[i >> 3] >> (7 - (i & 7)) & 1) != 0;
                    i++;
                }
        }
    }

    private void Mask(int mask)
    {
        for (var y = 0; y < Size; y++)
            for (var x = 0; x < Size; x++)
                if (!_fixed[x, y] && mask switch
                {
                    0 => (x + y) % 2 == 0, 1 => y % 2 == 0, 2 => x % 3 == 0, 3 => (x + y) % 3 == 0, 4 => (x / 3 + y / 2) % 2 == 0,
                    5 => x * y % 2 + x * y % 3 == 0, 6 => (x * y % 2 + x * y % 3) % 2 == 0, _ => ((x + y) % 2 + x * y % 3) % 2 == 0,
                }) _dark[x, y] ^= true;
    }

    /// <summary>How hard it is to read: long runs, blocks, what looks like a corner, and too much of one shade.</summary>
    private int Penalty()
    {
        int result = 0, dark = 0;
        for (var turn = 0; turn < 2; turn++)
            for (var a = 0; a < Size; a++)
            {
                var run = 0;
                var line = 0;
                for (var b = 0; b < Size; b++)
                {
                    bool At(int i) => turn == 0 ? _dark[i, a] : _dark[a, i];
                    run = b > 0 && At(b) == At(b - 1) ? run + 1 : 1;
                    if (run == 5) result += 3;
                    else if (run > 5) result++;
                    line = (line << 1 | (At(b) ? 1 : 0)) & 0x7FF;
                    if (b >= 10 && line is 0b10111010000 or 0b00001011101) result += 40;
                }
            }
        for (var y = 0; y < Size; y++)
            for (var x = 0; x < Size; x++)
            {
                if (_dark[x, y]) dark++;
                if (x > 0 && y > 0 && _dark[x, y] == _dark[x - 1, y] && _dark[x, y] == _dark[x, y - 1] && _dark[x, y] == _dark[x - 1, y - 1]) result += 3;
            }
        return result + Math.Abs(dark * 20 - Size * Size * 10) / (Size * Size) * 10;
    }
}

/// <summary>A QR code on white, with the quiet edge it needs.</summary>
public sealed class QrView : Control
{
    private readonly QrCode? _code;

    public QrView(string text, double side)
    {
        _code = QrCode.Of(text);
        (Width, Height) = (side, side);
    }

    public override void Render(DrawingContext context)
    {
        context.DrawRectangle(Brushes.White, null, new RoundedRect(new Rect(Bounds.Size), 16));
        if (_code is null) return;
        var module = Math.Min(Bounds.Width, Bounds.Height) / (_code.Size + 8);
        // Runs of dark squares as one piece each: no hairlines between them.
        var shape = new StreamGeometry();
        using (var pen = shape.Open())
            for (var y = 0; y < _code.Size; y++)
                for (var x = 0; x < _code.Size; x++)
                {
                    if (!_code[x, y]) continue;
                    var from = x;
                    while (x + 1 < _code.Size && _code[x + 1, y]) x++;
                    double l = (from + 4) * module, r = (x + 5) * module, t = (y + 4) * module, b = (y + 5) * module + 0.2;
                    pen.BeginFigure(new Point(l, t), true);
                    pen.LineTo(new Point(r, t));
                    pen.LineTo(new Point(r, b));
                    pen.LineTo(new Point(l, b));
                    pen.EndFigure(true);
                }
        context.DrawGeometry(Brushes.Black, null, shape);
    }
}
