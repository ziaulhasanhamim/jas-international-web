using System.Text;

namespace JASIntWeb.Services;

/// <summary>
/// Minimal, zero-dependency ISO/IEC 18004 QR Code SVG generator (Byte mode, Error Correction Level M, Versions 1-6).
/// Suitable for courier consignment IDs, invoice codes, and short tracking URLs.
/// </summary>
public static class QrCodeSvg
{
    private readonly record struct VersionSpec(
        int Version,
        int TotalCodewords,
        int EcCodewordsPerBlock,
        int Group1Blocks,
        int Group1DataCodewords,
        int Group2Blocks,
        int Group2DataCodewords,
        int[] AlignmentCenters)
    {
        public int TotalDataCodewords => (Group1Blocks * Group1DataCodewords) + (Group2Blocks * Group2DataCodewords);
    }

    // Error Correction Level M specs for Versions 1..6 (byte capacity up to 106 UTF-8 bytes)
    private static readonly VersionSpec[] Specs =
    [
        new(1, 26, 10, 1, 16, 0, 0, []),
        new(2, 44, 16, 1, 28, 0, 0, [6, 18]),
        new(3, 70, 26, 1, 44, 0, 0, [6, 22]),
        new(4, 100, 18, 2, 32, 0, 0, [6, 26]),
        new(5, 134, 24, 2, 43, 0, 0, [6, 30]),
        new(6, 172, 16, 4, 27, 0, 0, [6, 34])
    ];

    private static readonly byte[] ExpTable = BuildExpTable();
    private static readonly byte[] LogTable = BuildLogTable(ExpTable);

    public static string RenderSvg(string value, int quietZoneModules = 2)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;

        var bytes = Encoding.UTF8.GetBytes(value.Trim());
        var spec = SelectVersion(bytes.Length);
        if (spec is null)
        {
            bytes = bytes[..106];
            spec = Specs[^1];
        }

        var v = spec.Value;
        var dataCodewords = EncodeDataCodewords(bytes, v.TotalDataCodewords);
        var finalCodewords = BuildFinalMessage(dataCodewords, v);

        var size = (v.Version * 4) + 17;
        var matrix = new bool[size, size];
        var isFunction = new bool[size, size];

        DrawFunctionPatterns(matrix, isFunction, size, v.AlignmentCenters);
        DrawCodewords(matrix, isFunction, size, finalCodewords);

        var bestMask = 0;
        var bestPenalty = int.MaxValue;
        for (var mask = 0; mask < 8; mask++)
        {
            var candidate = (bool[,])matrix.Clone();
            ApplyMask(candidate, isFunction, size, mask);
            DrawFormatBits(candidate, isFunction, size, mask);
            var penalty = ComputePenaltyScore(candidate, size);
            if (penalty < bestPenalty)
            {
                bestPenalty = penalty;
                bestMask = mask;
            }
        }

        ApplyMask(matrix, isFunction, size, bestMask);
        DrawFormatBits(matrix, isFunction, size, bestMask);

        var totalSize = size + (quietZoneModules * 2);
        var sb = new StringBuilder(2048);
        sb.Append($"<svg class=\"barcode-qr\" xmlns=\"http://www.w3.org/2000/svg\" shape-rendering=\"crispEdges\" viewBox=\"0 0 {totalSize} {totalSize}\">");
        sb.Append($"<rect width=\"{totalSize}\" height=\"{totalSize}\" fill=\"#ffffff\"/>");
        sb.Append("<path fill=\"#000000\" d=\"");
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                if (matrix[y, x])
                {
                    sb.Append($"M{x + quietZoneModules},{y + quietZoneModules}h1v1h-1z");
                }
            }
        }
        sb.Append("\"/></svg>");
        return sb.ToString();
    }

    private static VersionSpec? SelectVersion(int byteCount)
    {
        foreach (var spec in Specs)
        {
            // Overhead: 4 bits mode + 8 bits byte length + 4 bits terminator = 16 bits = 2 bytes
            var maxBytes = spec.TotalDataCodewords - 2;
            if (byteCount <= maxBytes) return spec;
        }
        return null;
    }

    private static byte[] EncodeDataCodewords(byte[] payload, int capacity)
    {
        var bits = new List<int>(capacity * 8);
        AppendBits(bits, 0b0100, 4); // Byte mode
        AppendBits(bits, payload.Length, 8);
        foreach (var b in payload)
        {
            AppendBits(bits, b, 8);
        }

        var capacityBits = capacity * 8;
        var terminatorLen = Math.Min(4, capacityBits - bits.Count);
        AppendBits(bits, 0, terminatorLen);

        while (bits.Count % 8 != 0)
        {
            bits.Add(0);
        }

        var codewords = new List<byte>(capacity);
        for (var i = 0; i < bits.Count; i += 8)
        {
            byte b = 0;
            for (var j = 0; j < 8; j++)
            {
                b = (byte)((b << 1) | bits[i + j]);
            }
            codewords.Add(b);
        }

        var padToggle = true;
        while (codewords.Count < capacity)
        {
            codewords.Add(padToggle ? (byte)0xEC : (byte)0x11);
            padToggle = !padToggle;
        }

        return [.. codewords];
    }

    private static void AppendBits(List<int> dest, int value, int length)
    {
        for (var i = length - 1; i >= 0; i--)
        {
            dest.Add((value >> i) & 1);
        }
    }

    private static byte[] BuildFinalMessage(byte[] data, VersionSpec spec)
    {
        var blockCount = spec.Group1Blocks + spec.Group2Blocks;
        var dataBlocks = new byte[blockCount][];
        var ecBlocks = new byte[blockCount][];
        var divisor = ComputeReedSolomonDivisor(spec.EcCodewordsPerBlock);

        var offset = 0;
        for (var b = 0; b < blockCount; b++)
        {
            var len = b < spec.Group1Blocks ? spec.Group1DataCodewords : spec.Group2DataCodewords;
            var block = new byte[len];
            Array.Copy(data, offset, block, 0, len);
            offset += len;
            dataBlocks[b] = block;
            ecBlocks[b] = ComputeReedSolomonRemainder(block, divisor);
        }

        var result = new List<byte>(spec.TotalCodewords);
        var maxDataLen = Math.Max(spec.Group1DataCodewords, spec.Group2DataCodewords);
        for (var i = 0; i < maxDataLen; i++)
        {
            for (var b = 0; b < blockCount; b++)
            {
                if (i < dataBlocks[b].Length) result.Add(dataBlocks[b][i]);
            }
        }

        for (var i = 0; i < spec.EcCodewordsPerBlock; i++)
        {
            for (var b = 0; b < blockCount; b++)
            {
                result.Add(ecBlocks[b][i]);
            }
        }

        return [.. result];
    }

    private static void DrawFunctionPatterns(bool[,] matrix, bool[,] isFunction, int size, int[] alignCenters)
    {
        // Timing patterns
        for (var i = 0; i < size; i++)
        {
            var dark = (i & 1) == 0;
            SetFunctionModule(matrix, isFunction, 6, i, dark);
            SetFunctionModule(matrix, isFunction, i, 6, dark);
        }

        // Finder patterns + separators
        DrawFinderPattern(matrix, isFunction, size, 3, 3);
        DrawFinderPattern(matrix, isFunction, size, size - 4, 3);
        DrawFinderPattern(matrix, isFunction, size, 3, size - 4);

        // Alignment patterns
        for (var i = 0; i < alignCenters.Length; i++)
        {
            for (var j = 0; j < alignCenters.Length; j++)
            {
                if ((i == 0 && j == 0)
                    || (i == 0 && j == alignCenters.Length - 1)
                    || (i == alignCenters.Length - 1 && j == 0))
                {
                    continue;
                }
                DrawAlignmentPattern(matrix, isFunction, alignCenters[i], alignCenters[j]);
            }
        }

        // Dark module
        SetFunctionModule(matrix, isFunction, 8, size - 8, true);

        // Reserve format info coordinates (filled after masking)
        for (var i = 0; i < 9; i++)
        {
            if (i != 6)
            {
                SetFunctionModule(matrix, isFunction, 8, i, false);
                SetFunctionModule(matrix, isFunction, i, 8, false);
            }
        }
        for (var i = 0; i < 8; i++)
        {
            SetFunctionModule(matrix, isFunction, size - 1 - i, 8, false);
        }
        for (var i = 0; i < 7; i++)
        {
            SetFunctionModule(matrix, isFunction, 8, size - 7 + i, false);
        }
    }

    private static void DrawFinderPattern(bool[,] matrix, bool[,] isFunction, int size, int cx, int cy)
    {
        for (var dy = -4; dy <= 4; dy++)
        {
            for (var dx = -4; dx <= 4; dx++)
            {
                var x = cx + dx;
                var y = cy + dy;
                if (x < 0 || x >= size || y < 0 || y >= size) continue;
                var dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                var dark = dist != 2 && dist != 4;
                SetFunctionModule(matrix, isFunction, x, y, dark);
            }
        }
    }

    private static void DrawAlignmentPattern(bool[,] matrix, bool[,] isFunction, int cx, int cy)
    {
        for (var dy = -2; dy <= 2; dy++)
        {
            for (var dx = -2; dx <= 2; dx++)
            {
                var dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                SetFunctionModule(matrix, isFunction, cx + dx, cy + dy, dist != 1);
            }
        }
    }

    private static void SetFunctionModule(bool[,] matrix, bool[,] isFunction, int x, int y, bool dark)
    {
        matrix[y, x] = dark;
        isFunction[y, x] = true;
    }

    private static void DrawCodewords(bool[,] matrix, bool[,] isFunction, int size, byte[] data)
    {
        var bitIndex = 0;
        var totalBits = data.Length * 8;
        for (var right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6) right = 5;
            for (var vert = 0; vert < size; vert++)
            {
                for (var j = 0; j < 2; j++)
                {
                    var x = right - j;
                    var upward = ((right + 1) & 2) == 0;
                    var y = upward ? size - 1 - vert : vert;
                    if (!isFunction[y, x] && bitIndex < totalBits)
                    {
                        var byteIdx = bitIndex >> 3;
                        var bitPos = 7 - (bitIndex & 7);
                        matrix[y, x] = ((data[byteIdx] >> bitPos) & 1) != 0;
                        bitIndex++;
                    }
                }
            }
        }
    }

    private static void ApplyMask(bool[,] matrix, bool[,] isFunction, int size, int mask)
    {
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                if (isFunction[y, x]) continue;
                var invert = mask switch
                {
                    0 => (x + y) % 2 == 0,
                    1 => y % 2 == 0,
                    2 => x % 3 == 0,
                    3 => (x + y) % 3 == 0,
                    4 => (x / 3 + y / 2) % 2 == 0,
                    5 => (x * y) % 2 + (x * y) % 3 == 0,
                    6 => ((x * y) % 2 + (x * y) % 3) % 2 == 0,
                    7 => ((x + y) % 2 + (x * y) % 3) % 2 == 0,
                    _ => false
                };
                if (invert) matrix[y, x] = !matrix[y, x];
            }
        }
    }

    private static void DrawFormatBits(bool[,] matrix, bool[,] isFunction, int size, int mask)
    {
        // EC Level M indicator bits = 00
        var data = (0b00 << 3) | mask;
        var rem = data;
        for (var i = 0; i < 10; i++)
        {
            rem = (rem << 1) ^ (((rem >> 9) & 1) * 0x537);
        }
        var bits = ((data << 10) | rem) ^ 0x5412;

        for (var i = 0; i <= 5; i++)
        {
            matrix[i, 8] = ((bits >> i) & 1) != 0;
        }
        matrix[7, 8] = ((bits >> 6) & 1) != 0;
        matrix[8, 8] = ((bits >> 7) & 1) != 0;
        matrix[8, 7] = ((bits >> 8) & 1) != 0;
        for (var i = 9; i < 15; i++)
        {
            matrix[8, 14 - i] = ((bits >> i) & 1) != 0;
        }

        for (var i = 0; i < 8; i++)
        {
            matrix[8, size - 1 - i] = ((bits >> i) & 1) != 0;
        }
        for (var i = 8; i < 15; i++)
        {
            matrix[size - 15 + i, 8] = ((bits >> i) & 1) != 0;
        }
    }

    private static int ComputePenaltyScore(bool[,] matrix, int size)
    {
        var penalty = 0;

        // Horizontal and vertical runs of >= 5 identical modules
        for (var y = 0; y < size; y++)
        {
            var runColor = matrix[y, 0];
            var runLen = 1;
            for (var x = 1; x < size; x++)
            {
                if (matrix[y, x] == runColor)
                {
                    runLen++;
                    if (runLen == 5) penalty += 3;
                    else if (runLen > 5) penalty += 1;
                }
                else
                {
                    runColor = matrix[y, x];
                    runLen = 1;
                }
            }
        }
        for (var x = 0; x < size; x++)
        {
            var runColor = matrix[0, x];
            var runLen = 1;
            for (var y = 1; y < size; y++)
            {
                if (matrix[y, x] == runColor)
                {
                    runLen++;
                    if (runLen == 5) penalty += 3;
                    else if (runLen > 5) penalty += 1;
                }
                else
                {
                    runColor = matrix[y, x];
                    runLen = 1;
                }
            }
        }

        // 2x2 blocks
        for (var y = 0; y < size - 1; y++)
        {
            for (var x = 0; x < size - 1; x++)
            {
                var c = matrix[y, x];
                if (c == matrix[y, x + 1] && c == matrix[y + 1, x] && c == matrix[y + 1, x + 1])
                {
                    penalty += 3;
                }
            }
        }

        return penalty;
    }

    private static byte[] ComputeReedSolomonDivisor(int degree)
    {
        var result = new byte[degree];
        result[^1] = 1;
        byte root = 1;
        for (var i = 0; i < degree; i++)
        {
            for (var j = 0; j < degree; j++)
            {
                result[j] = MultiplyGf(result[j], root);
                if (j + 1 < degree) result[j] ^= result[j + 1];
            }
            root = MultiplyGf(root, 0x02);
        }
        return result;
    }

    private static byte[] ComputeReedSolomonRemainder(byte[] data, byte[] divisor)
    {
        var rem = new byte[divisor.Length];
        foreach (var b in data)
        {
            var factor = (byte)(b ^ rem[0]);
            Array.Copy(rem, 1, rem, 0, rem.Length - 1);
            rem[^1] = 0;
            for (var i = 0; i < divisor.Length; i++)
            {
                rem[i] ^= MultiplyGf(divisor[i], factor);
            }
        }
        return rem;
    }

    private static byte MultiplyGf(byte a, byte b)
    {
        if (a == 0 || b == 0) return 0;
        var sum = LogTable[a] + LogTable[b];
        if (sum >= 255) sum -= 255;
        return ExpTable[sum];
    }

    private static byte[] BuildExpTable()
    {
        var exp = new byte[256];
        var val = 1;
        for (var i = 0; i < 255; i++)
        {
            exp[i] = (byte)val;
            val <<= 1;
            if ((val & 0x100) != 0) val ^= 0x11D;
        }
        return exp;
    }

    private static byte[] BuildLogTable(byte[] exp)
    {
        var log = new byte[256];
        for (var i = 0; i < 255; i++)
        {
            log[exp[i]] = (byte)i;
        }
        return log;
    }
}
