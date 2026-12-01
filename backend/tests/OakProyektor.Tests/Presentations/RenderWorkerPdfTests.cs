using System.Diagnostics;
using OakProyektor.Core.Presentations;

namespace OakProyektor.Tests.Presentations;

/// <summary>
/// El conversor REAL con PDF SINTÉTICOS generados por código (nunca un PDF de terceros); necesita Windows (<c>Windows.Data.Pdf</c>) pero ni PowerPoint ni Office. Cubre lo que los spikes midieron: tamaños por proporción,
/// archivos defectuosos y con contraseña, tope de páginas, JPEG para lo que pasa de 3 MiB, miniaturas, rapidez de 15 páginas con fotos y que el conversor muere si su padre muere.
/// </summary>
public sealed class RenderWorkerPdfTests : IDisposable
{
    private readonly string _dir = WorkerHost.TempDir("pdf");
    public void Dispose() { try { Directory.Delete(Path.GetDirectoryName(_dir)!, recursive: true); } catch (IOException) { } }

    private string Pdf(string name, byte[] bytes) { var p = Path.Combine(_dir, name + ".pdf"); File.WriteAllBytes(p, bytes); return p; }
    private WorkerHost.Run Convert(string pdf, int longSide = 1920, int max = 100, long jpegOver = 3L << 20, int? parent = null) =>
        WorkerHost.Execute("--pdf", pdf, Path.Combine(_dir, "out-" + Guid.NewGuid().ToString("N")[..6]), longSide, max, jpegOver, parent);

    [DebugOnlyFact]
    public void A_page_that_fails_in_the_middle_becomes_a_gray_image_with_a_warning_and_the_rest_of_the_presentation_is_imported()
    {
        var run = WorkerHost.Execute("--pdf", Pdf("fail", TestPdf.Build(6, 960, 540)), Path.Combine(_dir, "out-fail"), failPages: "2");

        Assert.Equal(0, run.ExitCode);
        Assert.Null(run.Error);
        Assert.Equal(6, run.Slides.Count);                                                            // la presentación no pierde ninguna posición
        Assert.Equal(6, run.Done!.Slides);
        var warning = Assert.Single(run.Events, e => e.Event == "warning");
        Assert.Equal((ConversionErrorCodes.PageFailed, 2), (warning.Code, warning.Index!.Value));
        var gray = run.Slides[2];
        Assert.Equal((1920, 1080), (gray.Width!.Value, gray.Height!.Value));
        var path = Path.Combine(run.OutDir, gray.File!);
        Assert.True(TestPdf.IsPng(path)); Assert.Equal((1920, 1080), TestPdf.ImageSize(path));
        Assert.True(File.Exists(Path.Combine(run.OutDir, gray.Thumb!)));                              // también tiene miniatura
        Assert.All(run.Slides.Where(s => s.Index != 2), s => Assert.Equal((1920, 1080), (s.Width!.Value, s.Height!.Value)));
    }

    [DebugOnlyFact]
    public void Too_many_failing_pages_abort_the_conversion_instead_of_producing_a_gray_presentation()
    {
        var run = WorkerHost.Execute("--pdf", Pdf("fail4", TestPdf.Build(6, 960, 540)), Path.Combine(_dir, "out-fail4"), failPages: "0,1,2,3");   // 4 de 6: más de 3 y más de la mitad

        Assert.NotEqual(0, run.ExitCode);
        Assert.Equal(ConversionErrorCodes.Corrupt, run.Error!.Code);
        Assert.Null(run.Done);
    }

    /// <summary>
    /// El gancho de pruebas NO puede activarse en el ejecutable de PRODUCCIÓN: se construye el conversor en Release (a una carpeta temporal) y se le pide fallar una página con la variable puesta; debe IGNORARLA
    /// (las 6 páginas salen bien y sin aviso). Tarda lo que tarda compilar el conversor; se omite si no hay `dotnet` o el proyecto no se encuentra.
    /// </summary>
    [Fact]
    public void The_failing_pages_hook_does_not_exist_in_a_release_build_of_the_worker()
    {
        var csproj = FindWorkerProject();
        if (csproj is null || !CanRunDotnet()) return;                                            // sin SDK (instalación de pruebas sin código fuente): nada que comprobar
        var outDir = Path.Combine(_dir, "release-build");
        var build = Process.Start(new ProcessStartInfo("dotnet", $"build \"{csproj}\" -c Release -o \"{outDir}\" -p:FrontendCheck=false --nologo -v q") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
        var output = build.StandardOutput.ReadToEndAsync();
        Assert.True(build.WaitForExit(240_000), "No terminó de compilar el conversor en Release.");
        Assert.True(build.ExitCode == 0, "Falló la compilación Release del conversor: " + output.GetAwaiter().GetResult());

        var run = WorkerHost.Execute("--pdf", Pdf("release", TestPdf.Build(6, 960, 540)), Path.Combine(_dir, "out-release"), failPages: "2", exePath: Path.Combine(outDir, "OakProyektor.RenderWorker.exe"));
        Assert.Equal(0, run.ExitCode);
        Assert.Equal(6, run.Slides.Count);
        Assert.DoesNotContain(run.Events, e => e.Event == "warning");                              // ninguna página fue sustituida: el gancho no existe
    }

    private static string? FindWorkerProject()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            var candidate = Path.Combine(d.FullName, "src", "OakProyektor.RenderWorker", "OakProyektor.RenderWorker.csproj");
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static bool CanRunDotnet()
    {
        try { using var p = Process.Start(new ProcessStartInfo("dotnet", "--version") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!; return p.WaitForExit(15_000) && p.ExitCode == 0; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    [Fact]
    public void The_worker_exe_is_built_next_to_the_tests_and_bad_arguments_exit_with_64()
    {
        Assert.NotNull(WorkerHost.ExePath());
        var psi = new ProcessStartInfo(WorkerHost.ExePath()!, "--pdf") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        using var p = Process.Start(psi)!;
        Assert.True(p.WaitForExit(15000));
        Assert.Equal(64, p.ExitCode);
    }

    [Theory]
    [InlineData(960, 540, 1920, 1080)]        // 16:9
    [InlineData(720, 540, 1920, 1440)]        // 4:3
    [InlineData(595, 842, 1357, 1920)]        // A4 vertical: lado largo = alto
    public void Every_page_becomes_one_png_whose_long_side_is_the_requested_one_with_the_aspect_of_the_page(double w, double h, int expectedW, int expectedH)
    {
        var run = Convert(Pdf("p", TestPdf.Build(3, w, h)));

        Assert.Equal(0, run.ExitCode);
        Assert.Null(run.Error);
        Assert.Equal(3, run.Slides.Count);
        Assert.Equal(3, run.Events.Single(e => e.Event == "pages").Total);
        Assert.Equal((3, 0), (run.Done!.Slides, run.Done.Hidden));
        foreach (var s in run.Slides)
        {
            var path = Path.Combine(run.OutDir, s.File!);
            Assert.True(TestPdf.IsPng(path));
            Assert.Equal((expectedW, expectedH), TestPdf.ImageSize(path));
            Assert.Equal((expectedW, expectedH), (s.Width!.Value, s.Height!.Value));
            Assert.Equal(new FileInfo(path).Length, s.Bytes);
            var thumb = Path.Combine(run.OutDir, s.Thumb!);
            Assert.True(TestPdf.IsJpeg(thumb));
            var (tw, th) = TestPdf.ImageSize(thumb);
            Assert.Equal(320, Math.Max(tw, th));                                                   // la miniatura: lado largo 320
            Assert.InRange(Math.Abs(tw / (double)th - expectedW / (double)expectedH), 0, 0.02);
        }
        Assert.Equal(["001.png", "002.png", "003.png"], run.Slides.Select(s => s.File));          // en orden de página
        Assert.Equal([0, 1, 2], run.Slides.Select(s => s.Index!.Value));
    }

    [Fact]
    public void The_long_side_is_configurable_and_a_rotated_page_comes_out_already_rotated_and_a_huge_page_does_not_blow_up()
    {
        var small = Convert(Pdf("s", TestPdf.Build(1, 960, 540)), longSide: 960);
        Assert.Equal((960, 540), (small.Slides[0].Width!.Value, small.Slides[0].Height!.Value));
        var rotated = Convert(Pdf("r", TestPdf.Build(1, 960, 540, rotate: 90)));
        Assert.Equal((1080, 1920), (rotated.Slides[0].Width!.Value, rotated.Slides[0].Height!.Value));
        var huge = Convert(Pdf("h", TestPdf.Build(1, 960, 540, hugePage: true)));
        Assert.Equal(0, huge.ExitCode);
        Assert.Equal((1920, 1920), (huge.Slides[0].Width!.Value, huge.Slides[0].Height!.Value));  // una MediaBox de 14 400 pt sigue saliendo al tamaño pedido
    }

    [Fact]
    public void An_image_that_would_be_over_the_png_limit_is_recoded_to_jpeg_and_a_small_one_stays_png()
    {
        var noise = new TestPdf.RawImage(1280, 720, Noise: true, Seed: 7);                          // el ruido no se comprime: su PNG pesa varios MiB
        var pdf = Pdf("foto", TestPdf.Build(1, 960, 540, [noise]));

        var big = Convert(pdf);                                                                      // límite por omisión: 3 MiB
        Assert.Equal(0, big.ExitCode);
        var s = big.Slides.Single();
        Assert.EndsWith(".jpg", s.File);
        var path = Path.Combine(big.OutDir, s.File!);
        Assert.True(TestPdf.IsJpeg(path));
        Assert.Equal((1920, 1080), TestPdf.ImageSize(path));
        Assert.True(new FileInfo(path).Length < 3L << 20, "el JPEG debe pesar menos que el límite que lo provocó");
        Assert.False(File.Exists(Path.Combine(big.OutDir, "001.png")));                              // el PNG se borró

        var plain = Convert(Pdf("plano", TestPdf.Build(1, 960, 540)));
        Assert.EndsWith(".png", plain.Slides.Single().File);                                         // una diapositiva normal sigue siendo PNG
        var forced = Convert(Pdf("plano2", TestPdf.Build(1, 960, 540)), jpegOver: 10);               // con un límite diminuto todo pasa a JPEG
        Assert.EndsWith(".jpg", forced.Slides.Single().File);
    }

    [Fact]
    public void A_pdf_with_more_pages_than_the_limit_is_rejected_before_converting_anything()
    {
        var pdf = Pdf("muchas", TestPdf.Build(101, 960, 540));
        var run = Convert(pdf, max: 100);
        Assert.Equal(2, run.ExitCode);
        Assert.Equal(ConversionErrorCodes.TooManyPages, run.Error!.Code);
        Assert.Equal(101, run.Error.Count);
        Assert.Empty(run.Slides);
        Assert.Empty(Directory.GetFiles(run.OutDir));                                                // no se generó ni una imagen
        Assert.Equal(0, Convert(Pdf("justo", TestPdf.Build(100, 960, 540)), max: 100).ExitCode);      // 100 sí
    }

    [Fact]
    public void Damaged_empty_or_fake_pdfs_fail_to_load_with_a_clear_code_and_never_hang()
    {
        var good = TestPdf.Build(15, 960, 540);
        string[] corrupt =
        [
            Convert(Pdf("truncado", good[..(good.Length * 6 / 10)])).Error!.Code!,
            Convert(Pdf("sin-xref", good[..(good.Length - 60)])).Error!.Code!,
            Convert(Pdf("texto", "esto no es un pdf, es texto plano inventado"u8.ToArray())).Error!.Code!,
        ];
        Assert.All(corrupt, c => Assert.Equal(ConversionErrorCodes.Corrupt, c));
        var empty = Convert(Pdf("vacio", []));
        Assert.Equal((2, ConversionErrorCodes.Corrupt), (empty.ExitCode, empty.Error!.Code));
        Assert.StartsWith("0x", empty.Error.Hresult);                                                 // el HRESULT va como número, sin texto del sistema
    }

    [Fact]
    public void A_password_protected_pdf_is_reported_as_such_not_as_corrupt()
    {
        var run = Convert(Pdf("clave", TestPdf.Build(3, 960, 540, userPassword: "clave-de-prueba")));
        Assert.Equal(2, run.ExitCode);
        Assert.Equal(ConversionErrorCodes.PasswordProtected, run.Error!.Code);
        Assert.Equal("0x8007052B", run.Error.Hresult);
        Assert.Empty(run.Slides);
    }

    [Fact]
    public void Fifteen_pages_with_photos_convert_in_a_few_seconds_and_the_messages_carry_no_names_or_paths()
    {
        var photos = new[] { new TestPdf.RawImage(1600, 1000, false, 1), new TestPdf.RawImage(1600, 1000, false, 2), new TestPdf.RawImage(1600, 1000, true, 3) };
        var pdf = Pdf("quince-con-fotos-con-nombre-privado", TestPdf.Build(15, 720, 540, photos));
        var sw = Stopwatch.StartNew();

        var run = Convert(pdf);

        // Solo con esta prueba en marcha tarda ≈ 3–5 s (S2). Con toda la solución probándose en paralelo (muchos procesos hijo a la vez, el conversor con prioridad baja) llegó a 15 s: el tope es de «no se cuelga», no de rendimiento
        // (el rendimiento real lo guardan los tiempos límite medidos del supervisor, con sus propias pruebas).
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(45), $"15 páginas con fotos deben importarse sin colgarse (solo ≈ 3–5 s); tardó {sw.Elapsed.TotalSeconds:0.0} s");
        Assert.Equal(15, run.Slides.Count);
        Assert.All(run.Slides, s => Assert.Equal((1920, 1440), (s.Width!.Value, s.Height!.Value)));
        // Lo que el conversor cuenta son códigos y números (y los nombres de SUS archivos de salida), nunca la ruta ni el nombre del PDF.
        var text = string.Join("\n", run.RawLines);
        Assert.DoesNotContain("nombre-privado", text);
        Assert.DoesNotContain(_dir, text);
        Assert.DoesNotContain(":\\", text);
    }

    [Fact]
    public void The_worker_exits_by_itself_when_its_parent_process_dies()
    {
        // Un «padre» de mentira que muere a mitad de una conversión larga (muchas páginas con ruido).
        var photos = new[] { new TestPdf.RawImage(900, 600, true, 5) };
        var pdf = Pdf("larga", TestPdf.Build(100, 960, 540, photos));
        using var parent = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -Command Start-Sleep -Seconds 60") { CreateNoWindow = true, UseShellExecute = false })!;
        var exe = WorkerHost.ExePath()!;
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var a in new[] { "--pdf", pdf, Path.Combine(_dir, "out-larga"), "--long", "1920", "--max-slides", "100", "--parent", parent.Id.ToString() }) psi.ArgumentList.Add(a);
        using var worker = Process.Start(psi)!;
        _ = Task.Run(() => worker.StandardOutput.ReadToEnd());
        Thread.Sleep(700);
        Assert.False(worker.HasExited, "la conversión larga debía seguir en marcha");

        parent.Kill(entireProcessTree: true);

        Assert.True(worker.WaitForExit(15000), "el conversor debe morir cuando muere su padre");
        Assert.Equal(3, worker.ExitCode);
    }
}
