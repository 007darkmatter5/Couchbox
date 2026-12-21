namespace Couchbox.Apps.Media;

/// <summary>
/// A small QR code maker (byte mode, error correction level M, versions 1 to 10, so up to 213 characters). Couchbox has no shared QR drawing, so Media draws its own
/// for the first-launch card. Returns the black-and-white squares; the page draws them.
/// </summary>
public static class QrCode
{
    // Level M: error-correction codewords per block, then (blocks, data codewords per block) for the first and second group.
    private static readonly (int Ec, int N1, int D1, int N2, int D2)[] Blocks =
    [
        (10, 1, 16, 0, 0), (16, 1, 28, 0, 0), (26, 1, 44, 0, 0), (18, 2, 32, 0, 0), (24, 2, 43, 0, 0),
        (16, 4, 27, 0, 0), (18, 4, 31, 0, 0), (22, 2, 38, 2, 39), (22, 3, 36, 2, 37), (26, 4, 43, 1, 44),
    ];

    private static readonly int[][] Alignment =
    [
        [], [6, 18], [6, 22], [6, 26], [6, 30], [6, 34], [6, 22, 38], [6, 24, 42], [6, 26, 46], [6, 28, 50],
    ];

    public const int MaxLength = 213;

    /// <summary>The squares of the code (true is dark), without the quiet border. Null when the text is too long.</summary>
    public static bool[,]? Encode(string text)
    {
        var data = System.Text.Encoding.UTF8.GetBytes(text);
        var version = 0;
        for (var v = 1; v <= 10; v++)
        {
            var capacity = Blocks[v - 1].N1 * Blocks[v - 1].D1 + Blocks[v - 1].N2 * Blocks[v - 1].D2;
            var bits = 4 + (v < 10 ? 8 : 16) + data.Length * 8;
            if (bits <= capacity * 8)
            {
                version = v;
                break;
            }
        }

        if (version == 0)
        {
            return null;
        }

        var (ec, n1, d1, n2, d2) = Blocks[version - 1];
        var dataWords = n1 * d1 + n2 * d2;
        var bitList = new List<bool>();
        void Put(int value, int count)
        {
            for (var i = count - 1; i >= 0; i--)
            {
                bitList.Add(((value >> i) & 1) == 1);
            }
        }

        Put(0b0100, 4);
        Put(data.Length, version < 10 ? 8 : 16);
        foreach (var b in data)
        {
            Put(b, 8);
        }

        Put(0, Math.Min(4, dataWords * 8 - bitList.Count));
        while (bitList.Count % 8 != 0)
        {
            bitList.Add(false);
        }

        var words = new List<byte>();
        for (var i = 0; i < bitList.Count; i += 8)
        {
            var w = 0;
            for (var j = 0; j < 8; j++)
            {
                w = (w << 1) | (bitList[i + j] ? 1 : 0);
            }

            words.Add((byte)w);
        }

        for (var pad = 0; words.Count < dataWords; pad++)
        {
            words.Add(pad % 2 == 0 ? (byte)0xEC : (byte)0x11);
        }

        // Split into blocks, add the error-correction words, then interleave.
        var dataBlocks = new List<byte[]>();
        var offset = 0;
        for (var i = 0; i < n1 + n2; i++)
        {
            var len = i < n1 ? d1 : d2;
            dataBlocks.Add(words.Skip(offset).Take(len).ToArray());
            offset += len;
        }

        var ecBlocks = dataBlocks.Select(b => ReedSolomon(b, ec)).ToList();
        var final = new List<byte>();
        for (var i = 0; i < Math.Max(d1, d2); i++)
        {
            foreach (var b in dataBlocks)
            {
                if (i < b.Length)
                {
                    final.Add(b[i]);
                }
            }
        }

        for (var i = 0; i < ec; i++)
        {
            foreach (var b in ecBlocks)
            {
                final.Add(b[i]);
            }
        }

        var size = 17 + 4 * version;
        bool[,]? best = null;
        var bestScore = int.MaxValue;
        for (var mask = 0; mask < 8; mask++)
        {
            var grid = new bool[size, size];
            var reserved = new bool[size, size];
            DrawFunctionPatterns(grid, reserved, version);
            DrawData(grid, reserved, final, mask);
            DrawFormat(grid, mask, size);
            var score = Penalty(grid, size);
            if (score < bestScore)
            {
                bestScore = score;
                best = grid;
            }
        }

        return best;
    }

    // ---- Reed-Solomon over GF(256) --------------------------------------------------------------------------------------------

    private static readonly byte[] Exp = new byte[512];
    private static readonly byte[] Log = new byte[256];

    static QrCode()
    {
        var x = 1;
        for (var i = 0; i < 255; i++)
        {
            Exp[i] = (byte)x;
            Log[x] = (byte)i;
            x <<= 1;
            if (x >= 256)
            {
                x ^= 0x11D;
            }
        }

        for (var i = 255; i < 512; i++)
        {
            Exp[i] = Exp[i - 255];
        }
    }

    private static byte Mul(int a, int b) => a == 0 || b == 0 ? (byte)0 : Exp[Log[a] + Log[b]];

    private static byte[] ReedSolomon(byte[] data, int degree)
    {
        var generator = new byte[degree];
        generator[degree - 1] = 1;
        var root = 1;
        for (var i = 0; i < degree; i++)
        {
            for (var j = 0; j < degree; j++)
            {
                generator[j] = Mul(generator[j], root);
                if (j + 1 < degree)
                {
                    generator[j] ^= generator[j + 1];
                }
            }

            root = Mul(root, 2);
        }

        var result = new byte[degree];
        foreach (var b in data)
        {
            var factor = b ^ result[0];
            Array.Copy(result, 1, result, 0, degree - 1);
            result[degree - 1] = 0;
            for (var j = 0; j < degree; j++)
            {
                result[j] ^= Mul(generator[j], factor);
            }
        }

        return result;
    }

    // ---- drawing -----------------------------------------------------------------------------------------------------------------

    private static void Set(bool[,] grid, bool[,] reserved, int x, int y, bool dark)
    {
        if (x >= 0 && y >= 0 && x < grid.GetLength(0) && y < grid.GetLength(0))
        {
            grid[y, x] = dark;
            reserved[y, x] = true;
        }
    }

    private static void DrawFunctionPatterns(bool[,] grid, bool[,] reserved, int version)
    {
        var size = grid.GetLength(0);
        for (var i = 0; i < size; i++)
        {
            Set(grid, reserved, 6, i, i % 2 == 0);
            Set(grid, reserved, i, 6, i % 2 == 0);
        }

        foreach (var (cx, cy) in new[] { (3, 3), (size - 4, 3), (3, size - 4) })
        {
            for (var dy = -4; dy <= 4; dy++)
            {
                for (var dx = -4; dx <= 4; dx++)
                {
                    var d = Math.Max(Math.Abs(dx), Math.Abs(dy));
                    Set(grid, reserved, cx + dx, cy + dy, d != 2 && d != 4);
                }
            }
        }

        var pos = Alignment[version - 1];
        for (var i = 0; i < pos.Length; i++)
        {
            for (var j = 0; j < pos.Length; j++)
            {
                if ((i == 0 && j == 0) || (i == 0 && j == pos.Length - 1) || (i == pos.Length - 1 && j == 0))
                {
                    continue;
                }

                for (var dy = -2; dy <= 2; dy++)
                {
                    for (var dx = -2; dx <= 2; dx++)
                    {
                        Set(grid, reserved, pos[i] + dx, pos[j] + dy, Math.Max(Math.Abs(dx), Math.Abs(dy)) != 1);
                    }
                }
            }
        }

        // The format areas are reserved now and filled once the mask is known.
        for (var i = 0; i < 9; i++)
        {
            reserved[8, i] = reserved[i, 8] = true;
        }

        for (var i = 0; i < 8; i++)
        {
            reserved[8, size - 1 - i] = reserved[size - 1 - i, 8] = true;
        }

        Set(grid, reserved, 8, size - 8, true);
        if (version >= 7)
        {
            var rem = version;
            for (var i = 0; i < 12; i++)
            {
                rem = (rem << 1) ^ ((rem >> 11) * 0x1F25);
            }

            var bits = (version << 12) | rem;
            for (var i = 0; i < 18; i++)
            {
                var dark = ((bits >> i) & 1) == 1;
                var a = size - 11 + i % 3;
                var b = i / 3;
                Set(grid, reserved, a, b, dark);
                Set(grid, reserved, b, a, dark);
            }
        }
    }

    private static void DrawData(bool[,] grid, bool[,] reserved, List<byte> codewords, int mask)
    {
        var size = grid.GetLength(0);
        var bit = 0;
        var total = codewords.Count * 8;
        for (var right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6)
            {
                right = 5;
            }

            for (var vert = 0; vert < size; vert++)
            {
                for (var j = 0; j < 2; j++)
                {
                    var x = right - j;
                    var upward = ((right + 1) & 2) == 0;
                    var y = upward ? size - 1 - vert : vert;
                    if (reserved[y, x])
                    {
                        continue;
                    }

                    var dark = bit < total && ((codewords[bit >> 3] >> (7 - (bit & 7))) & 1) == 1;
                    bit++;
                    grid[y, x] = dark ^ MaskBit(mask, x, y);
                }
            }
        }
    }

    private static bool MaskBit(int mask, int x, int y) => mask switch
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

    private static void DrawFormat(bool[,] grid, int mask, int size)
    {
        // Level M is 00; BCH(15,5) with the fixed pattern 0x5412.
        var data = (0b00 << 3) | mask;
        var rem = data;
        for (var i = 0; i < 10; i++)
        {
            rem = (rem << 1) ^ ((rem >> 9) * 0x537);
        }

        var bits = ((data << 10) | rem) ^ 0x5412;
        bool Bit(int i) => ((bits >> i) & 1) == 1;
        for (var i = 0; i <= 5; i++)
        {
            grid[i, 8] = Bit(i);
        }

        grid[7, 8] = Bit(6);
        grid[8, 8] = Bit(7);
        grid[8, 7] = Bit(8);
        for (var i = 9; i < 15; i++)
        {
            grid[8, 14 - i] = Bit(i);
        }

        for (var i = 0; i < 8; i++)
        {
            grid[8, size - 1 - i] = Bit(i);
        }

        for (var i = 8; i < 15; i++)
        {
            grid[size - 15 + i, 8] = Bit(i);
        }

        grid[size - 8, 8] = true;
    }

    private static int Penalty(bool[,] g, int size)
    {
        var score = 0;
        for (var pass = 0; pass < 2; pass++)
        {
            for (var a = 0; a < size; a++)
            {
                var run = 1;
                var history = new List<int>();
                for (var b = 1; b < size; b++)
                {
                    var same = (pass == 0 ? g[a, b] == g[a, b - 1] : g[b, a] == g[b - 1, a]);
                    if (same)
                    {
                        run++;
                    }
                    else
                    {
                        if (run >= 5)
                        {
                            score += 3 + run - 5;
                        }

                        run = 1;
                    }
                }

                if (run >= 5)
                {
                    score += 3 + run - 5;
                }

                // The 1:1:3:1:1 look-alike of a finder pattern with 4 light squares beside it.
                for (var b = 0; b + 10 < size; b++)
                {
                    bool Cell(int i) => pass == 0 ? g[a, b + i] : g[b + i, a];
                    var p1 = Cell(0) && !Cell(1) && Cell(2) && Cell(3) && Cell(4) && !Cell(5) && Cell(6) && !Cell(7) && !Cell(8) && !Cell(9) && !Cell(10);
                    var p2 = !Cell(0) && !Cell(1) && !Cell(2) && !Cell(3) && Cell(4) && !Cell(5) && Cell(6) && Cell(7) && Cell(8) && !Cell(9) && Cell(10);
                    if (p1)
                    {
                        score += 40;
                    }

                    if (p2)
                    {
                        score += 40;
                    }
                }

                _ = history;
            }
        }

        for (var y = 0; y + 1 < size; y++)
        {
            for (var x = 0; x + 1 < size; x++)
            {
                if (g[y, x] == g[y, x + 1] && g[y, x] == g[y + 1, x] && g[y, x] == g[y + 1, x + 1])
                {
                    score += 3;
                }
            }
        }

        var dark = 0;
        foreach (var cell in g)
        {
            dark += cell ? 1 : 0;
        }

        var percent = dark * 100 / (size * size);
        return score + Math.Abs(percent - 50) / 5 * 10;
    }

    /// <summary>The code as an SVG picture: dark squares on a white card with a 4-square border.</summary>
    public static string ToSvg(bool[,] code)
    {
        var n = code.GetLength(0);
        var total = n + 8;
        var sb = new System.Text.StringBuilder();
        sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 ").Append(total).Append(' ').Append(total).Append("\" shape-rendering=\"crispEdges\"><rect width=\"").Append(total).Append("\" height=\"").Append(total).Append("\" fill=\"#fff\"/><path fill=\"#000\" d=\"");
        for (var y = 0; y < n; y++)
        {
            for (var x = 0; x < n; x++)
            {
                if (code[y, x])
                {
                    sb.Append('M').Append(x + 4).Append(' ').Append(y + 4).Append("h1v1h-1z");
                }
            }
        }

        return sb.Append("\"/></svg>").ToString();
    }
}
