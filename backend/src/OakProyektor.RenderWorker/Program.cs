using System.Diagnostics;
using System.Text;
using OakProyektor.Core.Presentations;

namespace OakProyektor.RenderWorker;

/// <summary>
/// Conversor de presentaciones a imágenes. Proceso HIJO de la aplicación: lee SOLO la copia local que le dan, escribe SOLO en la carpeta de salida que le dan y habla por la salida estándar con líneas de JSON
/// (<see cref="WorkerEvent"/>: códigos y números, nunca nombres ni texto de diapositivas). No toma la instancia única, no abre ventanas, no toca la base de datos ni <c>media\</c>.
/// <para><c>--pdf|--pptx &lt;entrada&gt; &lt;salida&gt; --long N --max-slides N --jpeg-over BYTES --parent PID</c>. Códigos de salida: 0 terminó; 2 terminó con un error ya informado; 64 argumentos incorrectos.</para>
/// </summary>
internal static class Program
{
    public const int ExitOk = 0, ExitError = 2, ExitBadArgs = 64;

    private static readonly object OutLock = new();
    private static Stream? _stdout;

    public static void Emit(WorkerEvent e)
    {
        lock (OutLock)
        {
            _stdout ??= Console.OpenStandardOutput();
            var bytes = Encoding.UTF8.GetBytes(WorkerProtocol.Serialize(e) + "\n");
            try { _stdout.Write(bytes); _stdout.Flush(); }
            catch (IOException) { /* la aplicación se fue: el vigilante del padre nos cierra enseguida */ }
        }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        if (!Options.TryParse(args, out var o)) return ExitBadArgs;
        WatchParent(o.ParentPid);
        try
        {
            Directory.CreateDirectory(o.OutDir);
            return o.Route == RenderRoute.Pdf ? PdfRoute.Run(o) : PowerPointRoute.Run(o);
        }
        catch (Exception ex)
        {
            // Lo que no se previó: un código y el HRESULT (número), jamás el mensaje (puede citar rutas).
            PowerPointRoute.KillOwnIfAny();
            Emit(new WorkerEvent("error", Code: ConversionErrorCodes.WorkerCrashed, Hresult: "0x" + ex.HResult.ToString("X8")));
            return ExitError;
        }
    }

    /// <summary>Si la aplicación muere, este proceso también (además del Job de Windows que la aplicación le pone): y cierra el PowerPoint que arrancó.</summary>
    private static void WatchParent(int parentPid)
    {
        if (parentPid <= 0) return;
        var t = new Thread(() =>
        {
            try
            {
                using var parent = Process.GetProcessById(parentPid);
                parent.WaitForExit();
            }
            catch (ArgumentException) { /* ya no existe */ }
            catch (Exception) { return; }
            PowerPointRoute.KillOwnIfAny();
            Environment.Exit(3);
        }) { IsBackground = true, Name = "parent-watch" };
        t.Start();
    }
}

internal sealed record Options(RenderRoute Route, string Input, string OutDir, int LongSide, int MaxSlides, long JpegOverBytes, int ParentPid)
{
    public static bool TryParse(string[] a, out Options options)
    {
        options = null!;
        if (a.Length < 3 || a[0] is not ("--pdf" or "--pptx")) return false;
        int longSide = 1920, max = 100, parent = 0; long jpegOver = 3L * 1024 * 1024;
        for (var i = 3; i < a.Length - 1; i++)
        {
            switch (a[i])
            {
                case "--long": if (!int.TryParse(a[i + 1], out longSide)) return false; break;
                case "--max-slides": if (!int.TryParse(a[i + 1], out max)) return false; break;
                case "--jpeg-over": if (!long.TryParse(a[i + 1], out jpegOver)) return false; break;
                case "--parent": if (!int.TryParse(a[i + 1], out parent)) return false; break;
            }
        }
        options = new Options(a[0] == "--pdf" ? RenderRoute.Pdf : RenderRoute.PowerPoint, Path.GetFullPath(a[1]), Path.GetFullPath(a[2]), Math.Clamp(longSide, 64, 16384), Math.Clamp(max, 1, 1000), Math.Max(1, jpegOver), parent);
        return true;
    }
}
