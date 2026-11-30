#pragma warning disable CA1416   // solo Windows: estas pruebas usan el registro y COM de PowerPoint
using System.Diagnostics;
using OakProyektor.Core.Presentations;

namespace OakProyektor.Tests.Presentations;

/// <summary>
/// El conversor REAL con PowerPoint REAL (Office 2019 en el equipo de la iglesia). Solo con <c>OAK_TEST_POWERPOINT=1</c>, con PowerPoint instalado y SIN ningún <c>POWERPNT</c> abierto (ver
/// <see cref="RealPowerPointFactAttribute"/>): la prueba arranca y cierra SU propio PowerPoint y no puede cerrar el de nadie. Las presentaciones las genera la propia prueba con PowerPoint (texto inventado).
/// </summary>
public sealed class RenderWorkerPowerPointTests : IClassFixture<RenderWorkerPowerPointTests.DecksFixture>
{
    public sealed class DecksFixture : IDisposable
    {
        public PowerPointFixtures.Decks? Decks { get; }
        private readonly string _root = WorkerHost.TempDir("pp");
        public DecksFixture()
        {
            // Solo se generan si las pruebas van a correr de verdad (si no, el atributo ya las omitió y aquí no se toca PowerPoint).
            if (Environment.GetEnvironmentVariable("OAK_TEST_POWERPOINT") == "1" && PowerPointFixtures.IsInstalled() && Process.GetProcessesByName("POWERPNT").Length == 0)
                Decks = PowerPointFixtures.Create(_root);
        }
        public string Root => _root;
        public void Dispose() { try { Directory.Delete(Path.GetDirectoryName(_root)!, recursive: true); } catch (IOException) { } }
    }

    private readonly DecksFixture _fx;
    public RenderWorkerPowerPointTests(DecksFixture fx) => _fx = fx;
    private WorkerHost.Run Convert(string deck, int longSide = 1920, int max = 100, int timeoutSeconds = 90) => WorkerHost.Execute("--pptx", deck, Path.Combine(_fx.Root, "out-" + Guid.NewGuid().ToString("N")[..6]), longSide, max, timeoutSeconds: timeoutSeconds);

    [RealPowerPointFact]
    public void Fifteen_slides_with_photos_and_one_hidden_become_fourteen_images_in_a_few_seconds_and_no_powerpoint_is_left()
    {
        var sw = Stopwatch.StartNew();
        var run = Convert(_fx.Decks!.Deck169);
        var elapsed = sw.Elapsed;

        Assert.Equal(0, run.ExitCode);
        Assert.Null(run.Error);
        Assert.Equal(14, run.Slides.Count);                                                          // la oculta se omitió
        Assert.Equal((14, 1), (run.Done!.Slides, run.Done.Hidden));
        var warning = run.Events.Single(e => e.Event == "warning");
        Assert.Equal(("hiddenSkipped", 1), (warning.Code, warning.Count));                            // con aviso
        foreach (var s in run.Slides)
        {
            Assert.Equal((1920, 1080), TestPdf.ImageSize(Path.Combine(run.OutDir, s.File!)));
            Assert.True(TestPdf.IsJpeg(Path.Combine(run.OutDir, s.Thumb!)));
        }
        Assert.True(elapsed < TimeSpan.FromSeconds(20), $"15 diapositivas con fotos deben importarse en pocos segundos (S3: ≈ 5–6 s); tardó {elapsed.TotalSeconds:0.0} s");
        // La instancia propia: anunciada con PID, hora de inicio y la VERSIÓN detectada (Office 2019 = 16.0).
        var ppt = run.Events.Single(e => e.Event == "powerpoint");
        Assert.True(ppt.StartedByUs);
        Assert.True(ppt.Pid > 0 && ppt.StartTicks > 0);
        Assert.StartsWith("16.", ppt.Version);
        Assert.False(string.IsNullOrWhiteSpace(ppt.Build));
        Assert.True(PowerPointFixtures.WaitForNone(TimeSpan.FromSeconds(10)), "el conversor no debe dejar ningún POWERPNT");
    }

    [RealPowerPointFact]
    public void The_original_file_is_neither_modified_nor_locked_and_four_by_three_keeps_its_aspect()
    {
        var before = System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(_fx.Decks!.Deck43));
        var run = Convert(_fx.Decks.Deck43);
        Assert.Equal(0, run.ExitCode);
        Assert.Equal(15, run.Slides.Count);
        Assert.All(run.Slides, s => Assert.Equal((1920, 1440), TestPdf.ImageSize(Path.Combine(run.OutDir, s.File!))));   // manda la proporción de la presentación
        Assert.Equal(before, System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(_fx.Decks.Deck43)));       // el original no cambió
        using (File.Open(_fx.Decks.Deck43, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }                    // y no quedó bloqueado
        Assert.True(PowerPointFixtures.WaitForNone(TimeSpan.FromSeconds(10)));
    }

    [RealPowerPointFact]
    public void A_legacy_ppt_converts_too_and_the_long_side_is_configurable()
    {
        var run = Convert(_fx.Decks!.Legacy, longSide: 1280);
        Assert.Equal(0, run.ExitCode);
        Assert.Equal(14, run.Slides.Count);
        Assert.All(run.Slides, s => Assert.Equal((1280, 720), TestPdf.ImageSize(Path.Combine(run.OutDir, s.File!))));
        Assert.True(PowerPointFixtures.WaitForNone(TimeSpan.FromSeconds(10)));
    }

    [RealPowerPointFact]
    public void More_slides_than_the_limit_are_refused_before_exporting_and_powerpoint_is_closed()
    {
        var run = Convert(_fx.Decks!.Deck169, max: 10);
        Assert.Equal(2, run.ExitCode);
        Assert.Equal(ConversionErrorCodes.TooManyPages, run.Error!.Code);
        Assert.Equal(14, run.Error.Count);
        Assert.Empty(run.Slides);
        Assert.True(PowerPointFixtures.WaitForNone(TimeSpan.FromSeconds(10)));
    }

    [RealPowerPointFact]
    public void A_password_protected_pptx_or_ppt_makes_the_window_watchdog_kill_only_our_powerpoint_in_seconds_with_the_attention_code()
    {
        foreach (var deck in new[] { _fx.Decks!.EncryptedPptx, _fx.Decks.EncryptedPpt })
        {
            var sw = Stopwatch.StartNew();
            var run = Convert(deck, timeoutSeconds: 30);                                              // sin la comprobación de firma de la aplicación: aquí actúa el vigilante
            Assert.Equal(2, run.ExitCode);
            Assert.Equal(ConversionErrorCodes.PowerPointNeedsAttention, run.Error!.Code);
            Assert.Empty(run.Slides);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(15), $"el diálogo debe cerrarse en segundos; tardó {sw.Elapsed.TotalSeconds:0.0} s");
            Assert.True(PowerPointFixtures.WaitForNone(TimeSpan.FromSeconds(10)), "no debe quedar ningún POWERPNT tras una contraseña");
        }
    }

    [RealPowerPointFact]
    public void A_truncated_pptx_fails_clearly_and_powerpoint_is_still_closed()
    {
        var run = Convert(_fx.Decks!.Truncated);
        Assert.Equal(2, run.ExitCode);
        Assert.Contains(run.Error!.Code, new[] { ConversionErrorCodes.PowerPointFailed, ConversionErrorCodes.PowerPointNeedsAttention });
        Assert.Empty(run.Slides);
        Assert.True(PowerPointFixtures.WaitForNone(TimeSpan.FromSeconds(15)), "tras un Open fallido Quit() puede no salir: el conversor lo mata por PID");
    }

    [RealPowerPointFact]
    public void With_a_powerpoint_already_open_the_worker_refuses_and_neither_that_process_nor_its_document_are_touched()
    {
        // «El PowerPoint del operador»: lo arranca la prueba (visible, con un documento) y es lo ÚNICO que cierra al terminar.
        int pid = 0; long ticks = 0;
        using var launched = Process.Start(new ProcessStartInfo(PowerPointExe(), $"\"{_fx.Decks!.Deck43}\"") { UseShellExecute = false })!;
        try
        {
            Thread.Sleep(8000);
            var powerPoint = Process.GetProcessesByName("POWERPNT").Single();
            ticks = powerPoint.StartTime.ToUniversalTime().Ticks; pid = powerPoint.Id;

            var run = Convert(_fx.Decks.Deck169);

            Assert.Equal(2, run.ExitCode);
            Assert.Equal(ConversionErrorCodes.PowerPointBusy, run.Error!.Code);
            Assert.Empty(run.Slides);
            Assert.DoesNotContain(run.Events, e => e.Event == "powerpoint");                          // ni siquiera creó un objeto de PowerPoint
            Assert.True(PowerPointFixtures.IsOwn(pid, ticks), "el PowerPoint abierto debe seguir vivo e intacto");
            Assert.Single(Process.GetProcessesByName("POWERPNT"));
        }
        finally
        {
            PowerPointFixtures.KillOwn(pid, ticks, TimeSpan.Zero);      // SOLO el PowerPoint que arrancó la prueba, por PID + hora de inicio; nunca por nombre
            PowerPointFixtures.WaitForNone(TimeSpan.FromSeconds(10));
        }
    }

    private static string PowerPointExe()
    {
        using var clsid = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(@"PowerPoint.Application\CLSID");
        using var server = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey($@"CLSID\{clsid!.GetValue("")}\LocalServer32");
        return ((string)server!.GetValue("")!).Replace("\"", "").Split("/")[0].Trim();
    }
}
