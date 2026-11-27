using System.IO.Compression;
using System.Text;

// 多图秀秀图标生成器：纯 C# 实现，不依赖 GDI+ 或第三方库。
// 生成 256x256 PNG（标题栏）与包含 16/24/32/48/64/128/256 七种尺寸的 ICO（窗口/任务栏）。
// 用法：dotnet run --project tools/IconGenerator/IconGenerator.csproj -- <输出目录>

var outputDir = args.Length > 0 ? args[0] : AppContext.BaseDirectory;
Directory.CreateDirectory(outputDir);
var pngPath = Path.Combine(outputDir, "app.png");
var icoPath = Path.Combine(outputDir, "app.ico");

// 设计稿基于 256 画布，所有坐标按比例缩放到目标尺寸。
const int design = 256;
var tiles = new (double X, double Y, double W, double H, double R)[]
{
    (48, 48, 100, 100, 14),   // 主图
    (156, 48, 52, 44, 10),    // 右上
    (156, 100, 52, 48, 10),   // 右中
    (48, 156, 100, 52, 12),   // 左下
    (156, 156, 52, 52, 10)    // 右下
};

int[] sizes = { 16, 24, 32, 48, 64, 128, 256 };
var pngs = new List<byte[]>();
foreach (var size in sizes)
{
    byte[] pixels = Render(size);
    pngs.Add(EncodePng(size, pixels));
}

File.WriteAllBytes(pngPath, pngs[^1]);
File.WriteAllBytes(icoPath, BuildIco(sizes, pngs));

Console.WriteLine($"PNG: {pngPath} ({new FileInfo(pngPath).Length} bytes)");
Console.WriteLine($"ICO: {icoPath} ({new FileInfo(icoPath).Length} bytes)");

// ===================== 渲染 =====================

byte[] Render(int size)
{
    var buffer = new byte[size * size * 4];
    double scale = size / (double)design;

    for (int y = 0; y < size; y++)
    {
        for (int x = 0; x < size; x++)
        {
            double sumR = 0, sumG = 0, sumB = 0, sumA = 0;

            // 2x2 超采样抗锯齿：每次采样独立合成，最后取平均。
            for (int sy = 0; sy < 2; sy++)
            {
                for (int sx = 0; sx < 2; sx++)
                {
                    double px = x + (sx + 0.5) / 2;
                    double py = y + (sy + 0.5) / 2;

                    double cr = 0, cg = 0, cb = 0, ca = 0;

                    // 背景圆角方块（蓝紫渐变，避开粉色）
                    double cover = RoundRectCoverage(px, py,
                        8 * scale, 8 * scale, (design - 16) * scale, (design - 16) * scale, 48 * scale);
                    if (cover > 0)
                    {
                        double t = Math.Clamp((px + py) / (2 * size), 0, 1);
                        var bg = new Pixel(
                            Lerp(58, 106, t), Lerp(108, 74, t), Lerp(230, 214, t), 255 * cover);
                        (cr, cg, cb, ca) = Over(bg, cr, cg, cb, ca);
                    }

                    // 白色拼图格子
                    foreach (var tile in tiles)
                    {
                        double tc = RoundRectCoverage(px, py,
                            tile.X * scale, tile.Y * scale, tile.W * scale, tile.H * scale, tile.R * scale);
                        if (tc > 0)
                            (cr, cg, cb, ca) = Over(new Pixel(255, 255, 255, 255 * tc), cr, cg, cb, ca);
                    }

                    sumR += cr;
                    sumG += cg;
                    sumB += cb;
                    sumA += ca;
                }
            }

            int i = (y * size + x) * 4;
            buffer[i] = (byte)Math.Clamp((int)Math.Round(sumR / 4), 0, 255);
            buffer[i + 1] = (byte)Math.Clamp((int)Math.Round(sumG / 4), 0, 255);
            buffer[i + 2] = (byte)Math.Clamp((int)Math.Round(sumB / 4), 0, 255);
            buffer[i + 3] = (byte)Math.Clamp((int)Math.Round(sumA / 4), 0, 255);
        }
    }

    return buffer;
}

// src-over 合成（非预乘 alpha）
static (double, double, double, double) Over(Pixel s, double dr, double dg, double db, double da)
{
    double sa = s.A / 255.0;
    double oa = sa + (da / 255.0) * (1 - sa);
    if (oa <= 0) return (0, 0, 0, 0);

    double[] Blend(double sc, double dc) => new[] { (sc * sa + dc * (da / 255.0) * (1 - sa)) / oa };

    return (
        Blend(s.R, dr)[0],
        Blend(s.G, dg)[0],
        Blend(s.B, db)[0],
        oa * 255);
}

static double RoundRectCoverage(double px, double py, double x, double y, double w, double h, double radius)
{
    double cx = x + w / 2;
    double cy = y + h / 2;
    double qx = Math.Abs(px - cx) - (w / 2 - radius);
    double qy = Math.Abs(py - cy) - (h / 2 - radius);
    double mx = Math.Max(qx, 0);
    double my = Math.Max(qy, 0);
    double dist = Math.Sqrt(mx * mx + my * my) + Math.Min(Math.Max(qx, qy), 0) - radius;
    return Math.Clamp(0.5 - dist, 0, 1);
}

static double Lerp(double a, double b, double t) => a + (b - a) * t;

// ===================== PNG 编码 =====================

static byte[] EncodePng(int size, byte[] rgba)
{
    using var raw = new MemoryStream();
    for (int y = 0; y < size; y++)
    {
        raw.WriteByte(0); // filter: none
        raw.Write(rgba, y * size * 4, size * 4);
    }

    using var compressed = new MemoryStream();
    using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        zlib.Write(raw.ToArray());

    using var png = new MemoryStream();
    png.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });

    var ihdr = new byte[13];
    WriteInt32BigEndian(ihdr, 0, size);
    WriteInt32BigEndian(ihdr, 4, size);
    ihdr[8] = 8;  // bit depth
    ihdr[9] = 6;  // color type: RGBA
    ihdr[10] = 0; // compression
    ihdr[11] = 0; // filter
    ihdr[12] = 0; // interlace
    WriteChunk(png, "IHDR", ihdr);
    WriteChunk(png, "IDAT", compressed.ToArray());
    WriteChunk(png, "IEND", Array.Empty<byte>());

    return png.ToArray();
}

static void WriteChunk(Stream stream, string type, byte[] data)
{
    var typeBytes = Encoding.ASCII.GetBytes(type);
    var length = new byte[4];
    WriteInt32BigEndian(length, 0, data.Length);
    stream.Write(length);
    stream.Write(typeBytes);
    stream.Write(data);

    var crcInput = new byte[typeBytes.Length + data.Length];
    typeBytes.CopyTo(crcInput, 0);
    data.CopyTo(crcInput, typeBytes.Length);
    uint crc = Crc32(crcInput);
    var crcBytes = new byte[4];
    WriteUInt32BigEndian(crcBytes, 0, crc);
    stream.Write(crcBytes);
}

static void WriteInt32BigEndian(byte[] buffer, int offset, int value)
{
    buffer[offset] = (byte)(value >> 24);
    buffer[offset + 1] = (byte)(value >> 16);
    buffer[offset + 2] = (byte)(value >> 8);
    buffer[offset + 3] = (byte)value;
}

static void WriteUInt32BigEndian(byte[] buffer, int offset, uint value)
{
    buffer[offset] = (byte)(value >> 24);
    buffer[offset + 1] = (byte)(value >> 16);
    buffer[offset + 2] = (byte)(value >> 8);
    buffer[offset + 3] = (byte)value;
}

static uint Crc32(byte[] data)
{
    uint crc = 0xFFFFFFFF;
    foreach (byte b in data)
    {
        crc ^= b;
        for (int i = 0; i < 8; i++)
            crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
    }
    return crc ^ 0xFFFFFFFF;
}

// ===================== ICO 封装 =====================

static byte[] BuildIco(int[] sizes, List<byte[]> pngs)
{
    using var ico = new MemoryStream();
    using var writer = new BinaryWriter(ico);

    writer.Write((ushort)0);          // reserved
    writer.Write((ushort)1);          // type: icon
    writer.Write((ushort)sizes.Length);

    int offset = 6 + 16 * sizes.Length;
    for (int i = 0; i < sizes.Length; i++)
    {
        byte dim = sizes[i] >= 256 ? (byte)0 : (byte)sizes[i];
        writer.Write(dim);
        writer.Write(dim);
        writer.Write((byte)0);        // colors
        writer.Write((byte)0);        // reserved
        writer.Write((ushort)1);      // planes
        writer.Write((ushort)32);     // bits per pixel
        writer.Write((uint)pngs[i].Length);
        writer.Write((uint)offset);
        offset += pngs[i].Length;
    }

    foreach (var png in pngs) writer.Write(png);
    writer.Flush();
    return ico.ToArray();
}

readonly record struct Pixel(double R, double G, double B, double A);
