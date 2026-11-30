using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

/// <summary>Spike S2: generar PDF sinteticos y renderizarlos con Windows.Data.Pdf midiendo tiempo, memoria y tamaños.</summary>
static class PdfSpike
{
    static double Mb(long b) => b / 1048576.0;

    public static async Task<int> GenerateAsync(string dir)
    {
        Directory.CreateDirectory(dir);
        var small = new List<PdfGen.ImageRef>(); var big = new List<PdfGen.ImageRef>();
        for (int i = 0; i < 4; i++) small.Add(new PdfGen.ImageRef(await ImageGen.EncodeAsync(3000, 2000, i + 1, true), 3000, 2000));
        big.Add(new PdfGen.ImageRef(await ImageGen.EncodeAsync(6000, 4000, 9, true), 6000, 4000));
        void Save(string name, byte[] b) { File.WriteAllBytes(Path.Combine(dir, name), b); Console.WriteLine($"gen {name} {Mb(b.Length):0.00} MiB"); }
        Save("p169-sinimg.pdf", PdfGen.Build(15, 960, 540, null));
        Save("p169-img.pdf", PdfGen.Build(15, 960, 540, small));
        Save("p43-sinimg.pdf", PdfGen.Build(15, 720, 540, null));
        Save("p43-img.pdf", PdfGen.Build(15, 720, 540, small));
        Save("p169-imgGrande.pdf", PdfGen.Build(15, 960, 540, big));
        Save("vertical-a4.pdf", PdfGen.Build(5, 595, 842, null));
        Save("rotado90.pdf", PdfGen.Build(3, 960, 540, null, rotate: 90));
        Save("mediabox-enorme.pdf", PdfGen.Build(2, 960, 540, null, bigMedia: true));
        Save("cifrado.pdf", PdfGen.Build(3, 960, 540, null, userPassword: "clave-de-prueba"));
        Save("p100.pdf", PdfGen.Build(100, 960, 540, small));
        var truncated = PdfGen.Build(15, 960, 540, small); Save("truncado.pdf", truncated[..(truncated.Length * 6 / 10)]);
        var noXref = PdfGen.Build(15, 960, 540, null); Save("sin-xref.pdf", noXref[..(noXref.Length - 60)]);
        File.WriteAllText(Path.Combine(dir, "no-es-pdf.pdf"), "esto no es un pdf, es texto plano inventado");
        File.WriteAllBytes(Path.Combine(dir, "vacio.pdf"), []);
        return 0;
    }

    public static async Task<int> RenderAsync(string pdf, string outDir, int longSide, bool jpegEncoder, bool saveFiles)
    {
        Directory.CreateDirectory(outDir);
        var proc = Process.GetCurrentProcess();
        var swAll = Stopwatch.StartNew();
        PdfDocument doc;
        var swLoad = Stopwatch.StartNew();
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(pdf));
            doc = await PdfDocument.LoadFromFileAsync(file);
        }
        catch (Exception ex) { Console.WriteLine($"  CARGA FALLO ({swLoad.ElapsedMilliseconds} ms): 0x{ex.HResult:X8} {ex.GetType().Name}"); return 2; }
        Console.WriteLine($"  carga {swLoad.ElapsedMilliseconds} ms, paginas={doc.PageCount}, conContrasena={doc.IsPasswordProtected}");
        long total = 0; double maxMs = 0, sumMs = 0; long wsStart = Environment.WorkingSet, wsMax = 0;
        for (uint i = 0; i < doc.PageCount; i++)
        {
            using var page = doc.GetPage(i);
            var sz = page.Size; // en puntos (1/72 pulg)
            double w = sz.Width, h = sz.Height; bool swap = page.Rotation != PdfPageRotation.Normal && false;
            double scale = longSide / Math.Max(w, h);
            uint dw = (uint)Math.Max(1, Math.Round(w * scale)), dh = (uint)Math.Max(1, Math.Round(h * scale));
            var opt = new PdfPageRenderOptions { DestinationWidth = dw, DestinationHeight = dh, BackgroundColor = Windows.UI.Color.FromArgb(255, 255, 255, 255) };
            if (jpegEncoder) opt.BitmapEncoderId = BitmapEncoder.JpegEncoderId;
            var sw = Stopwatch.StartNew();
            using var ms = new InMemoryRandomAccessStream();
            await page.RenderToStreamAsync(ms, opt);
            var bytes = new byte[ms.Size]; ms.Seek(0); await ms.ReadAsync(bytes.AsBuffer(), (uint)ms.Size, InputStreamOptions.None);
            sw.Stop();
            if (saveFiles) File.WriteAllBytes(Path.Combine(outDir, $"{i + 1:D3}{(jpegEncoder ? ".jpg" : ".png")}"), bytes);
            total += bytes.Length; sumMs += sw.Elapsed.TotalMilliseconds; maxMs = Math.Max(maxMs, sw.Elapsed.TotalMilliseconds);
            wsMax = Math.Max(wsMax, Environment.WorkingSet);
            if (i == 0) Console.WriteLine($"  pagina 1: {w:0}x{h:0} pt rot={page.Rotation} -> {dw}x{dh}px, {bytes.Length / 1024} KiB, {sw.ElapsedMilliseconds} ms, cabecera={(bytes.Length > 8 ? BitConverter.ToString(bytes, 0, 4) : "?")}");
        }
        proc.Refresh();
        Console.WriteLine($"  RESUMEN {(jpegEncoder ? "JPEG" : "PNG")} lado={longSide}: total {swAll.ElapsedMilliseconds} ms, render medio {sumMs / Math.Max(1, doc.PageCount):0.0} ms, max {maxMs:0.0} ms, bytes {Mb(total):0.00} MiB, WS inicio {Mb(wsStart):0} MiB, WS max {Mb(wsMax):0} MiB, WS fin {Mb(Environment.WorkingSet):0} MiB, pico {Mb(proc.PeakWorkingSet64):0} MiB");
        return 0;
    }

    public static async Task<int> SuiteAsync(string dir)
    {
        foreach (var f in new[] { "p169-sinimg", "p169-img", "p43-sinimg", "p43-img", "p169-imgGrande" })
        {
            Console.WriteLine($"== {f}");
            await RenderAsync(Path.Combine(dir, f + ".pdf"), Path.Combine(dir, "out", f + "-png1920"), 1920, false, true);
            await RenderAsync(Path.Combine(dir, f + ".pdf"), Path.Combine(dir, "out", f + "-jpg1920"), 1920, true, true);
        }
        Console.WriteLine("== alta calidad lado 3840");
        await RenderAsync(Path.Combine(dir, "p169-img.pdf"), Path.Combine(dir, "out", "alta"), 3840, false, true);
        return 0;
    }

    public static async Task<int> EdgeAsync(string dir)
    {
        foreach (var f in new[] { "vertical-a4", "rotado90", "mediabox-enorme", "cifrado", "truncado", "sin-xref", "no-es-pdf", "vacio", "p100" })
        {
            Console.WriteLine($"== {f}");
            var t = RenderAsync(Path.Combine(dir, f + ".pdf"), Path.Combine(dir, "out", f), 1920, false, f != "p100");
            var done = await Task.WhenAny(t, Task.Delay(60000));
            if (done != t) Console.WriteLine("  *** TIEMPO AGOTADO (60 s): colgado");
            else { try { await t; } catch (Exception ex) { Console.WriteLine($"  EXCEPCION 0x{ex.HResult:X8} {ex.GetType().Name}"); } }
        }
        return 0;
    }
}
