using System.Text;

namespace SuperAdmin.Rbac.Authentication;

/// <summary>
/// Small QR code encoder (ISO/IEC 18004): byte mode, error correction level M, versions 1 to 40.
/// Used for the authenticator setup QR code, rendered as inline SVG so the page needs no script and no image request.
/// The algorithm follows Project Nayuki's QR Code generator (MIT licence).
/// </summary>
internal sealed class QrCode
{
    // Level M, indexed by version (index 0 unused).
    private static readonly int[] EccCodewordsPerBlock =
    {
        -1, 10, 16, 26, 18, 24, 16, 18, 22, 22, 26, 30, 22, 22, 24, 24, 28, 28, 26, 26, 26,
        26, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28, 28,
    };

    private static readonly int[] ErrorCorrectionBlocks =
    {
        -1, 1, 1, 1, 2, 2, 4, 4, 4, 5, 5, 5, 8, 9, 9, 10, 10, 11, 13, 14, 16,
        17, 17, 18, 20, 21, 23, 25, 26, 28, 29, 31, 33, 35, 37, 38, 40, 43, 45, 47, 49,
    };

    private const int FormatBitsLevelM = 0;

    private readonly bool[,] _modules;
    private readonly bool[,] _isFunction;

    private QrCode(int version)
    {
        Version = version;
        Size = version * 4 + 17;
        _modules = new bool[Size, Size];
        _isFunction = new bool[Size, Size];
    }

    public int Version { get; }

    /// <summary>Modules per side, without the quiet zone.</summary>
    public int Size { get; }

    /// <summary>True for a dark module.</summary>
    public bool this[int x, int y] => _modules[y, x];

    public static QrCode Encode(string text)
    {
        var data = Encoding.UTF8.GetBytes(text);
        var version = 1;
        while (4 + CountBits(version) + data.Length * 8 > DataCodewords(version) * 8)
        {
            if (++version > 40)
            {
                throw new ArgumentException("The text is too long for a QR code.", nameof(text));
            }
        }

        var bits = new List<bool>();
        Append(bits, 0b0100, 4); // byte mode
        Append(bits, data.Length, CountBits(version));
        foreach (var b in data)
        {
            Append(bits, b, 8);
        }

        var capacity = DataCodewords(version) * 8;
        Append(bits, 0, Math.Min(4, capacity - bits.Count)); // terminator
        Append(bits, 0, (8 - bits.Count % 8) % 8);
        for (var pad = 0xEC; bits.Count < capacity; pad ^= 0xEC ^ 0x11)
        {
            Append(bits, pad, 8);
        }

        var codewords = new byte[bits.Count / 8];
        for (var i = 0; i < bits.Count; i++)
        {
            if (bits[i])
            {
                codewords[i >> 3] |= (byte)(1 << (7 - (i & 7)));
            }
        }

        var qr = new QrCode(version);
        qr.DrawFunctionPatterns();
        qr.DrawCodewords(qr.AddEccAndInterleave(codewords));

        var bestMask = 0;
        var minPenalty = int.MaxValue;
        for (var mask = 0; mask < 8; mask++)
        {
            qr.ApplyMask(mask);
            qr.DrawFormatBits(mask);
            var penalty = qr.Penalty();
            if (penalty < minPenalty)
            {
                bestMask = mask;
                minPenalty = penalty;
            }

            qr.ApplyMask(mask); // XOR again undoes it
        }

        qr.ApplyMask(bestMask);
        qr.DrawFormatBits(bestMask);
        return qr;
    }

    /// <summary>SVG with a white background and a quiet zone of <paramref name="border"/> modules. Scales to its container.</summary>
    public string ToSvg(int border = 4)
    {
        var size = Size + border * 2;
        var svg = new StringBuilder();
        svg.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 ").Append(size).Append(' ').Append(size)
            .Append("\" shape-rendering=\"crispEdges\" role=\"img\" aria-label=\"QR code\">")
            .Append("<rect width=\"100%\" height=\"100%\" fill=\"#fff\"/><path fill=\"#000\" d=\"");
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                if (_modules[y, x])
                {
                    svg.Append('M').Append(x + border).Append(',').Append(y + border).Append("h1v1h-1z");
                }
            }
        }

        return svg.Append("\"/></svg>").ToString();
    }

    private static int CountBits(int version) => version <= 9 ? 8 : 16;

    private static int RawDataModules(int version)
    {
        var result = (16 * version + 128) * version + 64;
        if (version >= 2)
        {
            var align = version / 7 + 2;
            result -= (25 * align - 10) * align - 55;
            if (version >= 7)
            {
                result -= 36;
            }
        }

        return result;
    }

    private static int DataCodewords(int version) =>
        RawDataModules(version) / 8 - EccCodewordsPerBlock[version] * ErrorCorrectionBlocks[version];

    private static void Append(List<bool> bits, int value, int length)
    {
        for (var i = length - 1; i >= 0; i--)
        {
            bits.Add(((value >> i) & 1) != 0);
        }
    }

    private void SetFunction(int x, int y, bool dark)
    {
        _modules[y, x] = dark;
        _isFunction[y, x] = true;
    }

    private void DrawFunctionPatterns()
    {
        for (var i = 0; i < Size; i++)
        {
            SetFunction(6, i, i % 2 == 0);
            SetFunction(i, 6, i % 2 == 0);
        }

        DrawFinder(3, 3);
        DrawFinder(Size - 4, 3);
        DrawFinder(3, Size - 4);

        var positions = AlignmentPositions();
        var n = positions.Length;
        for (var i = 0; i < n; i++)
        {
            for (var j = 0; j < n; j++)
            {
                // Not on the three finder corners.
                if (!((i == 0 && j == 0) || (i == 0 && j == n - 1) || (i == n - 1 && j == 0)))
                {
                    for (var dy = -2; dy <= 2; dy++)
                    {
                        for (var dx = -2; dx <= 2; dx++)
                        {
                            SetFunction(positions[i] + dx, positions[j] + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
                        }
                    }
                }
            }
        }

        DrawFormatBits(0); // reserves the area; drawn again with the chosen mask
        DrawVersion();
    }

    private void DrawFinder(int cx, int cy)
    {
        for (var dy = -4; dy <= 4; dy++)
        {
            for (var dx = -4; dx <= 4; dx++)
            {
                int x = cx + dx, y = cy + dy;
                if (x >= 0 && x < Size && y >= 0 && y < Size)
                {
                    var distance = Math.Max(Math.Abs(dx), Math.Abs(dy));
                    SetFunction(x, y, distance != 2 && distance != 4);
                }
            }
        }
    }

    private int[] AlignmentPositions()
    {
        if (Version == 1)
        {
            return Array.Empty<int>();
        }

        var count = Version / 7 + 2;
        var step = Version == 32 ? 26 : (Version * 4 + count * 2 + 1) / (count * 2 - 2) * 2;
        var result = new int[count];
        result[0] = 6;
        for (int i = count - 1, position = Size - 7; i >= 1; i--, position -= step)
        {
            result[i] = position;
        }

        return result;
    }

    private void DrawFormatBits(int mask)
    {
        var data = (FormatBitsLevelM << 3) | mask;
        var remainder = data;
        for (var i = 0; i < 10; i++)
        {
            remainder = (remainder << 1) ^ ((remainder >> 9) * 0x537);
        }

        var bits = ((data << 10) | remainder) ^ 0x5412;

        for (var i = 0; i <= 5; i++)
        {
            SetFunction(8, i, Bit(bits, i));
        }

        SetFunction(8, 7, Bit(bits, 6));
        SetFunction(8, 8, Bit(bits, 7));
        SetFunction(7, 8, Bit(bits, 8));
        for (var i = 9; i < 15; i++)
        {
            SetFunction(14 - i, 8, Bit(bits, i));
        }

        for (var i = 0; i < 8; i++)
        {
            SetFunction(Size - 1 - i, 8, Bit(bits, i));
        }

        for (var i = 8; i < 15; i++)
        {
            SetFunction(8, Size - 15 + i, Bit(bits, i));
        }

        SetFunction(8, Size - 8, true); // always dark
    }

    private void DrawVersion()
    {
        if (Version < 7)
        {
            return;
        }

        var remainder = Version;
        for (var i = 0; i < 12; i++)
        {
            remainder = (remainder << 1) ^ ((remainder >> 11) * 0x1F25);
        }

        var bits = (Version << 12) | remainder;
        for (var i = 0; i < 18; i++)
        {
            var dark = Bit(bits, i);
            int a = Size - 11 + i % 3, b = i / 3;
            SetFunction(a, b, dark);
            SetFunction(b, a, dark);
        }
    }

    private byte[] AddEccAndInterleave(byte[] data)
    {
        var blockCount = ErrorCorrectionBlocks[Version];
        var eccLength = EccCodewordsPerBlock[Version];
        var raw = RawDataModules(Version) / 8;
        var shortBlocks = blockCount - raw % blockCount;
        var shortLength = raw / blockCount;
        var divisor = ReedSolomonDivisor(eccLength);

        var blocks = new byte[blockCount][];
        for (int i = 0, k = 0; i < blockCount; i++)
        {
            var length = shortLength - eccLength + (i < shortBlocks ? 0 : 1);
            var block = new byte[shortLength + 1];
            Array.Copy(data, k, block, 0, length);
            var ecc = ReedSolomonRemainder(data.AsSpan(k, length), divisor);
            k += length;
            ecc.CopyTo(block, block.Length - eccLength);
            blocks[i] = block;
        }

        var result = new byte[raw];
        for (int i = 0, k = 0; i < blocks[0].Length; i++)
        {
            for (var j = 0; j < blockCount; j++)
            {
                // Short blocks have a padding byte at this index: skip it.
                if (i != shortLength - eccLength || j >= shortBlocks)
                {
                    result[k++] = blocks[j][i];
                }
            }
        }

        return result;
    }

    private static byte[] ReedSolomonDivisor(int degree)
    {
        var result = new byte[degree];
        result[degree - 1] = 1;
        var root = 1;
        for (var i = 0; i < degree; i++)
        {
            for (var j = 0; j < degree; j++)
            {
                result[j] = (byte)Multiply(result[j], root);
                if (j + 1 < degree)
                {
                    result[j] ^= result[j + 1];
                }
            }

            root = Multiply(root, 0x02);
        }

        return result;
    }

    private static byte[] ReedSolomonRemainder(ReadOnlySpan<byte> data, byte[] divisor)
    {
        var result = new byte[divisor.Length];
        foreach (var b in data)
        {
            var factor = b ^ result[0];
            Array.Copy(result, 1, result, 0, result.Length - 1);
            result[^1] = 0;
            for (var i = 0; i < result.Length; i++)
            {
                result[i] ^= (byte)Multiply(divisor[i], factor);
            }
        }

        return result;
    }

    // Multiplication in GF(2^8) modulo x^8 + x^4 + x^3 + x^2 + 1.
    private static int Multiply(int x, int y)
    {
        var z = 0;
        for (var i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }

        return z;
    }

    private void DrawCodewords(byte[] data)
    {
        var i = 0;
        for (var right = Size - 1; right >= 1; right -= 2)
        {
            if (right == 6)
            {
                right = 5; // skip the vertical timing column
            }

            for (var vertical = 0; vertical < Size; vertical++)
            {
                for (var j = 0; j < 2; j++)
                {
                    var x = right - j;
                    var upward = ((right + 1) & 2) == 0;
                    var y = upward ? Size - 1 - vertical : vertical;
                    if (!_isFunction[y, x] && i < data.Length * 8)
                    {
                        _modules[y, x] = Bit(data[i >> 3], 7 - (i & 7));
                        i++;
                    }
                }
            }
        }
    }

    private void ApplyMask(int mask)
    {
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                var invert = mask switch
                {
                    0 => (x + y) % 2 == 0,
                    1 => y % 2 == 0,
                    2 => x % 3 == 0,
                    3 => (x + y) % 3 == 0,
                    4 => (x / 3 + y / 2) % 2 == 0,
                    5 => x * y % 2 + x * y % 3 == 0,
                    6 => (x * y % 2 + x * y % 3) % 2 == 0,
                    _ => ((x + y) % 2 + x * y % 3) % 2 == 0,
                };
                if (invert && !_isFunction[y, x])
                {
                    _modules[y, x] = !_modules[y, x];
                }
            }
        }
    }

    // Penalty rules of ISO/IEC 18004 section 7.8.3; only used to pick the most readable mask.
    private int Penalty()
    {
        var penalty = 0;
        bool[] finderLike = { true, false, true, true, true, false, true, false, false, false, false };

        for (var pass = 0; pass < 2; pass++)
        {
            for (var a = 0; a < Size; a++)
            {
                var run = 1;
                for (var b = 0; b < Size; b++)
                {
                    var current = pass == 0 ? _modules[a, b] : _modules[b, a];
                    if (b > 0)
                    {
                        var previous = pass == 0 ? _modules[a, b - 1] : _modules[b - 1, a];
                        if (current == previous)
                        {
                            run++;
                        }
                        else
                        {
                            penalty += run >= 5 ? run - 2 : 0;
                            run = 1;
                        }
                    }

                    if (b + finderLike.Length <= Size)
                    {
                        bool forward = true, backward = true;
                        for (var k = 0; k < finderLike.Length; k++)
                        {
                            var module = pass == 0 ? _modules[a, b + k] : _modules[b + k, a];
                            forward &= module == finderLike[k];
                            backward &= module == finderLike[finderLike.Length - 1 - k];
                        }

                        penalty += (forward ? 40 : 0) + (backward ? 40 : 0);
                    }
                }

                penalty += run >= 5 ? run - 2 : 0;
            }
        }

        var dark = 0;
        for (var y = 0; y < Size; y++)
        {
            for (var x = 0; x < Size; x++)
            {
                dark += _modules[y, x] ? 1 : 0;
                if (x + 1 < Size && y + 1 < Size
                    && _modules[y, x] == _modules[y, x + 1]
                    && _modules[y, x] == _modules[y + 1, x]
                    && _modules[y, x] == _modules[y + 1, x + 1])
                {
                    penalty += 3;
                }
            }
        }

        var total = Size * Size;
        var k5 = (Math.Abs(dark * 20 - total * 10) + total - 1) / total - 1;
        return penalty + k5 * 10;
    }

    private static bool Bit(int value, int index) => ((value >> index) & 1) != 0;
}
