using OakProyektor.Core.Output;
using OakProyektor.Core.Presentations;
using OakProyektor.Tests.Core;

namespace OakProyektor.Tests.Presentations;

/// <summary>Las reglas puras de la importación: tamaños de imagen, validación de la fuente y de su firma, mensajes, tiempos y el protocolo del conversor.</summary>
public class PresentationRulesTests
{
    // ───────────── tamaño de las imágenes (decisiones 3 y 4) ─────────────

    [Theory]
    [InlineData(960, 540, 1920, 1920, 1080)]       // 16:9 → 1920×1080
    [InlineData(720, 540, 1920, 1920, 1440)]       // 4:3 → 1920×1440
    [InlineData(1440, 900, 1920, 1920, 1200)]      // 16:10
    [InlineData(595, 842, 1920, 1357, 1920)]       // A4 vertical: el LADO LARGO es el alto
    [InlineData(960, 540, 3840, 3840, 2160)]
    [InlineData(960, 540, 960, 960, 540)]
    [InlineData(19200, 19200, 1920, 1920, 1920)]   // una página enorme no desborda: el tamaño sale del lado largo pedido
    public void Images_keep_the_aspect_of_the_slide_with_the_long_side_at_the_requested_size(double w, double h, int longSide, int expectedW, int expectedH)
    {
        var (width, height) = SlideImagePlanner.Plan(w, h, longSide);
        Assert.Equal((expectedW, expectedH), (width, height));
        Assert.Equal(longSide, Math.Max(width, height));
        Assert.InRange(Math.Abs(width / (double)height - w / h) / (w / h), 0, 0.01);          // la proporción se conserva (nunca se estira ni se recorta)
    }

    [Fact]
    public void A_very_thin_strip_never_becomes_zero_pixels() => Assert.Equal((2, 1920), SlideImagePlanner.Plan(1, 1000, 1920));

    [Theory]
    [InlineData(0, 540)]
    [InlineData(960, -1)]
    [InlineData(double.NaN, 540)]
    [InlineData(double.PositiveInfinity, 540)]
    public void An_absent_or_absurd_page_size_falls_back_to_16_9_instead_of_failing(double w, double h) =>
        Assert.Equal((1920, 1080), SlideImagePlanner.Plan(w, h, 1920));

    // ───────────── la fuente ─────────────

    private static readonly IMediaFileSystem Fs = new FakeMediaFileSystem();

    [Theory]
    [InlineData(@"C:\datos\culto.pdf", PresentationSourceType.Pdf, RenderRoute.Pdf)]
    [InlineData(@"C:\datos\culto.PPTX", PresentationSourceType.Pptx, RenderRoute.PowerPoint)]
    [InlineData(@"C:\datos\culto.ppt", PresentationSourceType.Ppt, RenderRoute.PowerPoint)]
    [InlineData(@"  ""C:\datos\con comillas y ñ.pptx""  ", PresentationSourceType.Pptx, RenderRoute.PowerPoint)]
    [InlineData(@"\\servidor\recurso\culto.pdf", PresentationSourceType.Pdf, RenderRoute.Pdf)]        // de red: se lee UNA vez
    [InlineData(@"E:\usb\culto.pptx", PresentationSourceType.Pptx, RenderRoute.PowerPoint)]
    public void Accepted_sources_pick_the_right_route(string path, PresentationSourceType type, RenderRoute route)
    {
        var v = PresentationSourceValidator.Validate(path, Fs, 100L << 20);
        Assert.True(v.IsValid, v.Code);
        Assert.Equal((type, route), (v.Source!.SourceType, v.Source.Route));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("culto.pptx")]                       // no absoluta
    [InlineData(@"C:\datos\culto.pptm")]             // con macros
    [InlineData(@"C:\datos\culto.odp")]
    [InlineData(@"C:\datos\culto.pps")]
    [InlineData(@"C:\datos\culto.docx")]
    [InlineData(@"C:\datos\culto")]
    [InlineData(@"\\.\C:\culto.pptx")]               // ruta de dispositivo
    [InlineData(@"C:\datos\culto.pptx:secreto")]     // flujo alternativo
    [InlineData(@"C:\datos\CON.pptx")]               // nombre reservado
    [InlineData("C:\\datos\\cu*lto.pptx")]
    public void Unsupported_or_dangerous_sources_are_rejected_before_touching_anything(string? path)
    {
        var fs = new FakeMediaFileSystem();
        var v = PresentationSourceValidator.Validate(path, fs, 100L << 20);
        Assert.False(v.IsValid);
        Assert.Equal(ConversionErrorCodes.SourceInvalid, v.Code);
        if (path is not null && path.EndsWith(".pptm", StringComparison.Ordinal)) Assert.Empty(fs.Probed);          // ni siquiera se mira el archivo
    }

    [Fact]
    public void Empty_missing_and_oversized_files_are_rejected_with_their_reason_and_the_limit_is_exact()
    {
        var fs = new FakeMediaFileSystem();
        fs.Files[@"C:\datos\vacio.pdf"] = new FileProbe(true, 0, null);
        fs.Files[@"C:\datos\falta.pdf"] = new FileProbe(false, 0, null);
        fs.Files[@"C:\datos\justo.pdf"] = new FileProbe(true, 100L << 20, null);
        fs.Files[@"C:\datos\grande.pdf"] = new FileProbe(true, (100L << 20) + 1, null);
        Assert.Equal(ConversionErrorCodes.SourceInvalid, PresentationSourceValidator.Validate(@"C:\datos\vacio.pdf", fs, 100L << 20).Code);
        Assert.Equal(ConversionErrorCodes.SourceInvalid, PresentationSourceValidator.Validate(@"C:\datos\falta.pdf", fs, 100L << 20).Code);
        Assert.True(PresentationSourceValidator.Validate(@"C:\datos\justo.pdf", fs, 100L << 20).IsValid);
        Assert.Equal(ConversionErrorCodes.TooLarge, PresentationSourceValidator.Validate(@"C:\datos\grande.pdf", fs, 100L << 20).Code);
        Assert.False(PresentationSourceValidator.IsSupportedExtension(@"C:\datos\a.pptm"));
        Assert.True(PresentationSourceValidator.IsSupportedExtension(@"C:\datos\a.PDF"));
    }

    private static readonly byte[] Zip = [0x50, 0x4B, 0x03, 0x04, 0, 0, 0, 0];
    private static readonly byte[] Ole = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

    [Fact]
    public void The_signature_of_the_local_copy_decides_without_reading_the_contents_and_an_encrypted_pptx_is_a_compound_document()
    {
        Assert.Null(PresentationSourceValidator.CheckSignature(PresentationSourceType.Pptx, Zip));
        Assert.Equal(ConversionErrorCodes.PasswordProtected, PresentationSourceValidator.CheckSignature(PresentationSourceType.Pptx, Ole));   // cifrado: PowerPoint abriría un diálogo visible (S3)
        Assert.Equal(ConversionErrorCodes.Corrupt, PresentationSourceValidator.CheckSignature(PresentationSourceType.Pptx, "no es un zip"u8));
        Assert.Equal(ConversionErrorCodes.Corrupt, PresentationSourceValidator.CheckSignature(PresentationSourceType.Pptx, []));
        Assert.Null(PresentationSourceValidator.CheckSignature(PresentationSourceType.Ppt, Ole));
        Assert.Equal(ConversionErrorCodes.Corrupt, PresentationSourceValidator.CheckSignature(PresentationSourceType.Ppt, Zip));                 // un .pptx renombrado a .ppt
        Assert.Null(PresentationSourceValidator.CheckSignature(PresentationSourceType.Pdf, "%PDF-1.7\n"u8));
        var offset = new byte[1000]; "%PDF-1.4"u8.CopyTo(offset.AsSpan(900));
        Assert.Null(PresentationSourceValidator.CheckSignature(PresentationSourceType.Pdf, offset));                                              // la firma puede no estar en el byte 0 (basura previa)
        var late = new byte[2000]; "%PDF-1.4"u8.CopyTo(late.AsSpan(1500));
        Assert.Equal(ConversionErrorCodes.NotPdf, PresentationSourceValidator.CheckSignature(PresentationSourceType.Pdf, late));                  // pero solo en el primer KiB
        Assert.Equal(ConversionErrorCodes.NotPdf, PresentationSourceValidator.CheckSignature(PresentationSourceType.Pdf, "<html>"u8));
        Assert.Equal(ConversionErrorCodes.NotPdf, PresentationSourceValidator.CheckSignature(PresentationSourceType.Pdf, []));
    }

    [Theory]
    [InlineData(unchecked((int)0x8007052B), ConversionErrorCodes.PasswordProtected)]
    [InlineData(unchecked((int)0x80004005), ConversionErrorCodes.Corrupt)]
    [InlineData(unchecked((int)0x80048018), ConversionErrorCodes.Corrupt)]
    [InlineData(unchecked((int)0x80048014), ConversionErrorCodes.Corrupt)]
    [InlineData(unchecked((int)0x8004808E), ConversionErrorCodes.Corrupt)]
    public void A_pdf_that_fails_to_load_is_classified_by_hresult(int hresult, string expected) => Assert.Equal(expected, PdfFailure.Classify(hresult));

    // ───────────── mensajes y tiempos ─────────────

    [Fact]
    public void The_messages_about_powerpoint_end_with_the_pdf_way_out_except_the_one_for_an_open_powerpoint_which_says_exactly_what_to_do()
    {
        Assert.Equal("PowerPoint está abierto. Cierra PowerPoint (guarda tus cambios) y vuelve a importar.", PresentationMessages.For(ConversionErrorCodes.PowerPointBusy));
        Assert.Equal("Exporta la presentación a PDF desde PowerPoint (Archivo → Exportar → PDF) e impórtala.", PresentationMessages.PdfHint);
        foreach (var code in new[] { ConversionErrorCodes.PowerPointMissing, ConversionErrorCodes.PowerPointNeedsAttention, ConversionErrorCodes.PowerPointFailed })
            Assert.EndsWith(PresentationMessages.PdfHint, PresentationMessages.For(code));
        foreach (var code in new[] { ConversionErrorCodes.ConvertStalled, ConversionErrorCodes.ConvertTimeout, ConversionErrorCodes.WorkerCrashed })
        {
            Assert.EndsWith(PresentationMessages.PdfHint, PresentationMessages.For(code, RenderRoute.PowerPoint));      // por PowerPoint: la salida del PDF
            Assert.DoesNotContain("PDF", PresentationMessages.For(code, RenderRoute.Pdf));                                // por PDF no tiene sentido decirlo
        }
        Assert.Contains("contraseña", PresentationMessages.For(ConversionErrorCodes.PasswordProtected, RenderRoute.Pdf));
        // Ningún mensaje deja un marcador sin rellenar ni cita rutas.
        foreach (var field in typeof(ConversionErrorCodes).GetFields().Select(f => (string)f.GetValue(null)!))
        {
            var text = PresentationMessages.For(field, RenderRoute.PowerPoint);
            Assert.False(string.IsNullOrWhiteSpace(text));
            Assert.DoesNotContain("{", text); Assert.DoesNotContain(@":\", text);
        }
    }

    [Fact]
    public void The_timeouts_are_the_measured_ones_with_margin_and_the_total_grows_with_the_slides_up_to_a_cap()
    {
        var ppt = RenderTimeouts.For(RenderRoute.PowerPoint);
        var pdf = RenderTimeouts.For(RenderRoute.Pdf);
        Assert.Equal((45, 20), (ppt.StartupNoProgress.TotalSeconds, ppt.PerSlideNoProgress.TotalSeconds));
        Assert.Equal((20, 20), (pdf.StartupNoProgress.TotalSeconds, pdf.PerSlideNoProgress.TotalSeconds));
        Assert.Equal(60 + 5 * 15, ppt.TotalFor(15).TotalSeconds);       // 15 diapositivas: 135 s para algo que se midió en ≈ 5 s
        Assert.Equal(30 + 3 * 15, pdf.TotalFor(15).TotalSeconds);
        Assert.Equal(TimeSpan.FromMinutes(10), ppt.TotalFor(100000));
        Assert.Equal(TimeSpan.FromMinutes(5), pdf.TotalFor(100000));
        Assert.True(ppt.TotalFor(100) < TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(1));
        Assert.Equal((100L << 20, 100, 1920, 3L << 20), (PresentationImportLimits.Default.MaxSourceBytes, PresentationImportLimits.Default.MaxSlides, PresentationImportLimits.Default.LongSidePx, PresentationImportLimits.Default.PngToJpegBytes));
    }

    // ───────────── protocolo del conversor ─────────────

    [Fact]
    public void Worker_events_round_trip_in_one_line_and_noise_or_garbage_is_ignored_without_throwing()
    {
        var e = new WorkerEvent("slide", Index: 3, File: "004.png", Thumb: "004.thumb.jpg", Width: 1920, Height: 1080, Bytes: 12345);
        var line = WorkerProtocol.Serialize(e);
        Assert.DoesNotContain('\n', line);
        Assert.DoesNotContain("phase", line);                                  // los nulos no viajan
        Assert.Equal(e, WorkerProtocol.TryParse(line));
        var ppt = new WorkerEvent("powerpoint", Pid: 1234, StartTicks: 639316102588781644, StartedByUs: true, Version: "16.0", Build: "19127");
        Assert.Equal(ppt, WorkerProtocol.TryParse(WorkerProtocol.Serialize(ppt)));
        foreach (var junk in new[] { null, "", "   ", "hola", "{", "{\"x\":1}", "[1,2]", "{\"event\":\"\"}", "{\"event\":5}", "\0\0" })
            Assert.Null(WorkerProtocol.TryParse(junk));
    }
}
