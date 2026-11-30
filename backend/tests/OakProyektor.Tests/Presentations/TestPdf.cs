using System.Security.Cryptography;
using System.Text;

namespace OakProyektor.Tests.Presentations;

/// <summary>
/// Escritor mínimo de PDF SINTÉTICO para las pruebas (rectángulos de colores, texto inventado en Helvetica e imágenes RGB sin comprimir generadas por código): nunca un PDF de terceros. Es el del spike S2 sin la
/// dependencia de WinRT (las imágenes van en bruto, así que este proyecto sigue siendo <c>net10.0</c>). También produce PDF con rotación, página enorme y «con contraseña» (cifrado estándar RC4 de 40 bits solo en
/// los datos de acceso: el contenido no se cifra, porque la carga se detiene en la contraseña).
/// </summary>
internal static class TestPdf
{
    /// <summary>Una imagen RGB de 8 bits sin comprimir. <paramref name="Noise"/>: ruido (incomprimible: su PNG pesa mucho); si no, un degradado.</summary>
    public sealed record RawImage(int Width, int Height, bool Noise, int Seed)
    {
        public byte[] Pixels()
        {
            var data = new byte[Width * Height * 3];
            var rnd = new Random(Seed);
            if (Noise) { rnd.NextBytes(data); return data; }
            for (var y = 0; y < Height; y++)
                for (var x = 0; x < Width; x++)
                {
                    var i = (y * Width + x) * 3;
                    data[i] = (byte)(255 * x / Math.Max(1, Width - 1)); data[i + 1] = (byte)(255 * y / Math.Max(1, Height - 1)); data[i + 2] = (byte)((x + y + Seed) & 255);
                }
            return data;
        }
    }

    private static byte[] A(string s) => Encoding.Latin1.GetBytes(s);
    private static byte[] Concat(params byte[][] parts) { using var m = new MemoryStream(); foreach (var p in parts) m.Write(p); return m.ToArray(); }

    public static byte[] Build(int pages, double widthPt, double heightPt, IReadOnlyList<RawImage>? images = null, int rotate = 0, string? userPassword = null, bool hugePage = false)
    {
        var objs = new List<byte[]> { Array.Empty<byte>(), Array.Empty<byte>(), A("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>") };   // 1 = catálogo, 2 = páginas, 3 = fuente
        int Add(byte[] body) { objs.Add(body); return objs.Count; }
        var imageIds = new List<int>();
        if (images is not null)
            foreach (var im in images)
            {
                var px = im.Pixels();
                imageIds.Add(Add(Concat(A($"<< /Type /XObject /Subtype /Image /Width {im.Width} /Height {im.Height} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Length {px.Length} >>\nstream\n"), px, A("\nendstream"))));
            }
        var pageIds = new List<int>();
        for (var p = 1; p <= pages; p++)
        {
            var sb = new StringBuilder();
            sb.Append(FormattableString.Invariant($"q {0.10 + 0.05 * (p % 5):0.00} {0.15 + 0.04 * (p % 7):0.00} {0.35 + 0.05 * (p % 4):0.00} rg 0 0 {widthPt} {heightPt} re f Q\n"));
            sb.Append(FormattableString.Invariant($"BT /F1 {heightPt / 10:0} Tf 1 1 1 rg {widthPt * 0.06:0} {heightPt * 0.85:0} Td (Diapositiva {p}) Tj ET\n"));
            for (var l = 0; l < 3; l++)
                sb.Append(FormattableString.Invariant($"BT /F1 {heightPt / 22:0} Tf 0.9 0.9 0.6 rg {widthPt * 0.06:0} {heightPt * (0.72 - 0.07 * l):0} Td (Texto inventado de prueba, linea {l + 1}) Tj ET\n"));
            var xobject = "";
            if (imageIds.Count > 0)
            {
                var im = images![p % imageIds.Count];
                double boxW = widthPt * 0.9, boxH = heightPt * 0.9, sc = Math.Min(boxW / im.Width, boxH / im.Height);
                sb.Append(FormattableString.Invariant($"q {im.Width * sc:0.##} 0 0 {im.Height * sc:0.##} {widthPt * 0.05:0.##} {heightPt * 0.05:0.##} cm /Im{p % imageIds.Count} Do Q\n"));
                xobject = " /XObject << " + string.Join(" ", imageIds.Select((id, i) => $"/Im{i} {id} 0 R")) + " >>";
            }
            var content = A(sb.ToString());
            var contentId = Add(Concat(A($"<< /Length {content.Length} >>\nstream\n"), content, A("endstream")));
            var media = hugePage ? "[0 0 14400 14400]" : FormattableString.Invariant($"[0 0 {widthPt} {heightPt}]");
            pageIds.Add(Add(A($"<< /Type /Page /Parent 2 0 R /MediaBox {media} /Rotate {rotate} /Contents {contentId} 0 R /Resources << /Font << /F1 3 0 R >>{xobject} >> >>")));
        }
        objs[0] = A("<< /Type /Catalog /Pages 2 0 R >>");
        objs[1] = A($"<< /Type /Pages /Count {pages} /Kids [{string.Join(" ", pageIds.Select(i => i + " 0 R"))}] >>");
        var trailerExtra = "";
        if (userPassword is not null)
        {
            var (o, u) = EncryptEntries(userPassword);
            var eId = Add(A($"<< /Filter /Standard /V 1 /R 2 /O <{Convert.ToHexString(o)}> /U <{Convert.ToHexString(u)}> /P -4 >>"));
            trailerExtra = $" /Encrypt {eId} 0 R /ID [<{Convert.ToHexString(DocId)}> <{Convert.ToHexString(DocId)}>]";
        }
        using var ms = new MemoryStream();
        ms.Write(A("%PDF-1.4\n%âãÏÓ\n"));
        var offsets = new List<int>();
        for (var i = 0; i < objs.Count; i++) { offsets.Add((int)ms.Position); ms.Write(A($"{i + 1} 0 obj\n")); ms.Write(objs[i]); ms.Write(A("\nendobj\n")); }
        var xref = (int)ms.Position;
        ms.Write(A($"xref\n0 {objs.Count + 1}\n0000000000 65535 f \n"));
        foreach (var off in offsets) ms.Write(A($"{off:D10} 00000 n \n"));
        ms.Write(A($"trailer\n<< /Size {objs.Count + 1} /Root 1 0 R{trailerExtra} >>\nstartxref\n{xref}\n%%EOF\n"));
        return ms.ToArray();
    }

    // ---- Cifrado estándar V1/R2 (RC4 de 40 bits): solo O y U, para que Windows.Data.Pdf pida la contraseña.
    private static readonly byte[] DocId = Enumerable.Range(1, 16).Select(i => (byte)(i * 7)).ToArray();
    private static readonly byte[] Pad = Convert.FromHexString("28BF4E5E4E758A4164004E56FFFA01082E2E00B6D0683E802F0CA9FE6453697A");
    private static byte[] Padded(string pw) { var b = Encoding.Latin1.GetBytes(pw); var r = new byte[32]; Array.Copy(b, r, Math.Min(32, b.Length)); Array.Copy(Pad, 0, r, Math.Min(32, b.Length), 32 - Math.Min(32, b.Length)); return r; }
    private static byte[] Rc4(byte[] key, byte[] data)
    {
        var s = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray(); var j = 0;
        for (var i = 0; i < 256; i++) { j = (j + s[i] + key[i % key.Length]) & 255; (s[i], s[j]) = (s[j], s[i]); }
        var o = new byte[data.Length]; int a = 0, b = 0;
        for (var k = 0; k < data.Length; k++) { a = (a + 1) & 255; b = (b + s[a]) & 255; (s[a], s[b]) = (s[b], s[a]); o[k] = (byte)(data[k] ^ s[(s[a] + s[b]) & 255]); }
        return o;
    }
    private static (byte[] O, byte[] U) EncryptEntries(string userPw)
    {
        var o = Rc4(MD5.HashData(Padded("propietario-" + userPw)).Take(5).ToArray(), Padded(userPw));
        var key = MD5.HashData(Concat(Padded(userPw), o, BitConverter.GetBytes(-4), DocId)).Take(5).ToArray();
        return (o, Rc4(key, Pad));
    }

    // ---- Lectura de dimensiones (PNG / JPEG) para comprobar el tamaño de lo que genera el conversor.
    public static (int Width, int Height) ImageSize(string path)
    {
        var b = File.ReadAllBytes(path);
        if (b.Length > 24 && b[0] == 0x89 && b[1] == 0x50) return ((b[16] << 24) | (b[17] << 16) | (b[18] << 8) | b[19], (b[20] << 24) | (b[21] << 16) | (b[22] << 8) | b[23]);
        if (b.Length > 4 && b[0] == 0xFF && b[1] == 0xD8)
        {
            var i = 2;
            while (i + 9 < b.Length)
            {
                if (b[i] != 0xFF) { i++; continue; }
                var marker = b[i + 1];
                if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC) return ((b[i + 7] << 8) | b[i + 8], (b[i + 5] << 8) | b[i + 6]);
                i += 2 + ((b[i + 2] << 8) | b[i + 3]);
            }
        }
        throw new InvalidDataException("no es PNG ni JPEG");
    }

    public static bool IsPng(string path) { using var f = File.OpenRead(path); var h = new byte[4]; f.ReadExactly(h); return h[0] == 0x89 && h[1] == 0x50 && h[2] == 0x4E && h[3] == 0x47; }
    public static bool IsJpeg(string path) { using var f = File.OpenRead(path); var h = new byte[3]; f.ReadExactly(h); return h[0] == 0xFF && h[1] == 0xD8 && h[2] == 0xFF; }
}
