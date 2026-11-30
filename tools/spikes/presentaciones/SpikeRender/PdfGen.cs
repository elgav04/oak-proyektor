using System.Security.Cryptography;
using System.Text;

/// <summary>Escritor minimo de PDF SINTETICO (rectangulos, texto inventado en Helvetica e imagenes JPEG generadas). Para los spikes y, si sirve, para las pruebas.</summary>
sealed class PdfGen
{
    public sealed record ImageRef(byte[] Jpeg, int W, int H);

    readonly List<byte[]> _objs = new();   // indice 0 = objeto 1
    readonly Dictionary<int, int> _offsets = new();

    int Add(byte[] body) { _objs.Add(body); return _objs.Count; }
    static byte[] A(string s) => Encoding.Latin1.GetBytes(s);

    public static byte[] Build(int pages, double wPt, double hPt, IReadOnlyList<ImageRef>? images, int rotate = 0, string? userPassword = null, bool bigMedia = false)
    {
        var g = new PdfGen();
        // Reservamos 1 = catalogo, 2 = paginas, 3 = fuente; luego imagenes; luego paginas y contenidos.
        g._objs.Add(Array.Empty<byte>()); g._objs.Add(Array.Empty<byte>());
        g.Add(A("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"));
        var imgIds = new List<int>();
        if (images is not null)
            foreach (var im in images)
            {
                var head = A($"<< /Type /XObject /Subtype /Image /Width {im.W} /Height {im.H} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {im.Jpeg.Length} >>\nstream\n");
                imgIds.Add(g.Add(Concat(head, im.Jpeg, A("\nendstream"))));
            }
        var pageIds = new List<int>();
        for (int p = 1; p <= pages; p++)
        {
            var sb = new StringBuilder();
            double r = 0.10 + 0.05 * (p % 5), gg = 0.15 + 0.04 * (p % 7), b = 0.35 + 0.05 * (p % 4);
            sb.Append(FormattableString.Invariant($"q {r:0.00} {gg:0.00} {b:0.00} rg 0 0 {wPt} {hPt} re f Q\n"));
            sb.Append(FormattableString.Invariant($"BT /F1 {hPt / 10:0} Tf 1 1 1 rg {wPt * 0.06:0} {hPt * 0.85:0} Td (Diapositiva {p}) Tj ET\n"));
            for (int l = 0; l < 4; l++)
                sb.Append(FormattableString.Invariant($"BT /F1 {hPt / 22:0} Tf 0.9 0.9 0.6 rg {wPt * 0.06:0} {hPt * (0.72 - 0.07 * l):0} Td (Texto inventado de prueba, linea {l + 1} de la diapositiva {p}) Tj ET\n"));
            string xobj = "";
            if (imgIds.Count > 0)
            {
                var im = images![p % imgIds.Count];
                double boxW = wPt * 0.5, boxH = hPt * 0.42, sc = Math.Min(boxW / im.W, boxH / im.H);
                double dw = im.W * sc, dh = im.H * sc;
                sb.Append(FormattableString.Invariant($"q {dw:0.##} 0 0 {dh:0.##} {wPt * 0.06:0.##} {hPt * 0.08:0.##} cm /Im{p % imgIds.Count} Do Q\n"));
                xobj = " /XObject << " + string.Join(" ", imgIds.Select((id, i) => $"/Im{i} {id} 0 R")) + " >>";
            }
            var content = A(sb.ToString());
            int cId = g.Add(Concat(A($"<< /Length {content.Length} >>\nstream\n"), content, A("endstream")));
            string media = bigMedia ? "[0 0 14400 14400]" : FormattableString.Invariant($"[0 0 {wPt} {hPt}]");
            int pId = g.Add(A($"<< /Type /Page /Parent 2 0 R /MediaBox {media} /Rotate {rotate} /Contents {cId} 0 R /Resources << /Font << /F1 3 0 R >>{xobj} >> >>"));
            pageIds.Add(pId);
        }
        g._objs[1] = A($"<< /Type /Pages /Count {pages} /Kids [{string.Join(" ", pageIds.Select(i => i + " 0 R"))}] >>");
        string enc = "";
        if (userPassword is not null)
        {
            var (o, u) = EncryptEntries(userPassword);
            int eId = g.Add(A($"<< /Filter /Standard /V 1 /R 2 /O <{Convert.ToHexString(o)}> /U <{Convert.ToHexString(u)}> /P -4 >>"));
            enc = $" /Encrypt {eId} 0 R /ID [<{Convert.ToHexString(Id)}> <{Convert.ToHexString(Id)}>]";
        }
        g._objs[0] = A("<< /Type /Catalog /Pages 2 0 R >>");

        using var ms = new MemoryStream();
        void W(byte[] bytes) => ms.Write(bytes);
        W(A("%PDF-1.4\n%\xE2\xE3\xCF\xD3\n"));
        for (int i = 0; i < g._objs.Count; i++)
        {
            g._offsets[i + 1] = (int)ms.Position;
            W(A($"{i + 1} 0 obj\n")); W(g._objs[i]); W(A("\nendobj\n"));
        }
        int xref = (int)ms.Position;
        W(A($"xref\n0 {g._objs.Count + 1}\n0000000000 65535 f \n"));
        for (int i = 1; i <= g._objs.Count; i++) W(A($"{g._offsets[i]:D10} 00000 n \n"));
        W(A($"trailer\n<< /Size {g._objs.Count + 1} /Root 1 0 R{enc} >>\nstartxref\n{xref}\n%%EOF\n"));
        return ms.ToArray();
    }

    static byte[] Concat(params byte[][] parts) { using var m = new MemoryStream(); foreach (var p in parts) m.Write(p); return m.ToArray(); }

    // ---- Cifrado estandar V1/R2 (RC4 de 40 bits) solo para producir un PDF «con contraseña»: el contenido NO se cifra (el spike solo comprueba que la carga pide la contraseña).
    static readonly byte[] Id = Enumerable.Range(1, 16).Select(i => (byte)(i * 7)).ToArray();
    static readonly byte[] Pad = Convert.FromHexString("28BF4E5E4E758A4164004E56FFFA01082E2E00B6D0683E802F0CA9FE6453697A");
    static byte[] Padded(string pw) { var b = Encoding.Latin1.GetBytes(pw); var r = new byte[32]; Array.Copy(b, r, Math.Min(32, b.Length)); Array.Copy(Pad, 0, r, Math.Min(32, b.Length), 32 - Math.Min(32, b.Length)); return r; }
    static byte[] Rc4(byte[] key, byte[] data)
    {
        var s = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray(); int j = 0;
        for (int i = 0; i < 256; i++) { j = (j + s[i] + key[i % key.Length]) & 255; (s[i], s[j]) = (s[j], s[i]); }
        var o = new byte[data.Length]; int a = 0, b = 0;
        for (int k = 0; k < data.Length; k++) { a = (a + 1) & 255; b = (b + s[a]) & 255; (s[a], s[b]) = (s[b], s[a]); o[k] = (byte)(data[k] ^ s[(s[a] + s[b]) & 255]); }
        return o;
    }
    static (byte[] O, byte[] U) EncryptEntries(string userPw)
    {
        var okey = MD5.HashData(Padded("owner-" + userPw)).Take(5).ToArray();
        var o = Rc4(okey, Padded(userPw));
        var p = BitConverter.GetBytes(-4);
        var key = MD5.HashData(Concat(Padded(userPw), o, p, Id)).Take(5).ToArray();
        return (o, Rc4(key, Pad));
    }
}
