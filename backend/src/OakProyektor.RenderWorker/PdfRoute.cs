using System.Runtime.InteropServices;
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using OakProyektor.Core.Presentations;

namespace OakProyektor.RenderWorker;

/// <summary>
/// Ruta PDF (respaldo): <c>Windows.Data.Pdf</c>, incluido en Windows. Una página a la vez (la memoria máxima es la de UNA página), con el LADO LARGO a <c>--long</c> y la proporción de la propia página (S2: 15 páginas con
/// fotos en ≈ 3 s; los PDF defectuosos fallan al CARGAR en menos de 100 ms con un HRESULT distinto por causa). Una página que falla se sustituye por una imagen gris y se avisa; si fallan más de 3 o la mitad, se aborta.
/// </summary>
internal static class PdfRoute
{
    public static int Run(Options o) => RunAsync(o).GetAwaiter().GetResult();

    private static async Task<int> RunAsync(Options o)
    {
        PdfDocument doc;
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(o.Input);
            doc = await PdfDocument.LoadFromFileAsync(file);
        }
        catch (Exception ex)
        {
            Program.Emit(new WorkerEvent("error", Code: PdfFailure.Classify(ex.HResult), Hresult: "0x" + ex.HResult.ToString("X8")));
            return Program.ExitError;
        }

        var total = (int)doc.PageCount;
        if (total == 0) { Program.Emit(new WorkerEvent("error", Code: ConversionErrorCodes.EmptyPresentation)); return Program.ExitError; }
        if (total > o.MaxSlides) { Program.Emit(new WorkerEvent("error", Code: ConversionErrorCodes.TooManyPages, Count: total)); return Program.ExitError; }
        Program.Emit(new WorkerEvent("pages", Total: total));

        var failed = 0;
        var forcedFailures = ForcedFailures();
        for (var i = 0; i < total; i++)
        {
            var name = (i + 1).ToString("D3");
            var png = Path.Combine(o.OutDir, name + ".png");
            var thumb = Path.Combine(o.OutDir, name + ".thumb.jpg");
            int w, h;
            try
            {
                if (forcedFailures.Contains(i)) throw new InvalidOperationException("página fallida a propósito (solo pruebas)");
                using var page = doc.GetPage((uint)i);
                (w, h) = SlideImagePlanner.Plan(page.Size.Width, page.Size.Height, o.LongSide);   // Size viene en DIP de 96 ppp y ya con la rotación: solo importa la proporción
                await RenderAsync(page, png, w, h, jpeg: false);
                var (tw, th) = SlideImagePlanner.Plan(page.Size.Width, page.Size.Height, ImageTools.ThumbLongSide);
                await RenderAsync(page, thumb, tw, th, jpeg: true);
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException or IOException)
            {
                failed++;
                if (failed > 3 || failed * 2 > total)
                {
                    Program.Emit(new WorkerEvent("error", Code: ConversionErrorCodes.Corrupt, Hresult: "0x" + ex.HResult.ToString("X8")));
                    return Program.ExitError;
                }
                (w, h) = SlideImagePlanner.Plan(1280, 720, o.LongSide);
                await ImageTools.WriteGrayPlaceholderAsync(png, w, h);
                await ImageTools.MakeThumbnailAsync(png, thumb);
                Program.Emit(new WorkerEvent("warning", Code: ConversionErrorCodes.PageFailed, Index: i, Hresult: "0x" + ex.HResult.ToString("X8")));
            }
            var final = await ImageTools.RecodeIfLargeAsync(png, o.JpegOverBytes);       // fotografías a página completa: el PNG pasaría de 3 MiB
            Program.Emit(new WorkerEvent("slide", Index: i, File: Path.GetFileName(final), Thumb: Path.GetFileName(thumb), Width: w, Height: h, Bytes: new FileInfo(final).Length));
            Program.Emit(new WorkerEvent("progress", Phase: "converting", Done: i + 1, Total: total));
        }
        Program.Emit(new WorkerEvent("done", Slides: total, Hidden: 0));
        return Program.ExitOk;
    }

    /// <summary>
    /// Gancho SOLO de pruebas: <c>OAK_RENDERWORKER_TEST_FAIL_PAGES=2,5</c> hace fallar esas páginas (índice desde 0) como si el renderizador de Windows fallara a mitad de un PDF que sí cargó, algo que no se puede fabricar con un PDF
    /// sintético. Solo existe en compilaciones Debug (`#if DEBUG`): el ejecutable publicado la ignora.
    /// </summary>
    private static HashSet<int> ForcedFailures() =>
#if DEBUG
        [.. (Environment.GetEnvironmentVariable("OAK_RENDERWORKER_TEST_FAIL_PAGES") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(s => int.TryParse(s, out var n) ? n : -1)];
#else
        [];   // en el ejecutable PUBLICADO (Release) el gancho NO EXISTE: la variable se ignora (hay una prueba que construye el Release y lo comprueba)
#endif

    private static async Task RenderAsync(PdfPage page, string path, int w, int h, bool jpeg)
    {
        var options = new PdfPageRenderOptions { DestinationWidth = (uint)w, DestinationHeight = (uint)h, BackgroundColor = Windows.UI.Color.FromArgb(255, 255, 255, 255) };
        if (jpeg) options.BitmapEncoderId = BitmapEncoder.JpegEncoderId;
        using var ms = new InMemoryRandomAccessStream();
        await page.RenderToStreamAsync(ms, options);
        await File.WriteAllBytesAsync(path, await ImageTools.ReadAllAsync(ms));
    }
}
