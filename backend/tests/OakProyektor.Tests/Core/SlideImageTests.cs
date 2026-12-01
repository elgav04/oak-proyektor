using OakProyektor.Core.Output;

namespace OakProyektor.Tests.Core;

/// <summary>La imagen de una diapositiva de presentación (v20): solo URL de archivo local ya validadas por el backend, hasta 3 de precarga, y el origen «presentation».</summary>
public sealed class SlideImageTests
{
    private const string Url = "file:///C:/Users/x/AppData/Local/Oak-Proyektor/media/files/ab/abc.png";

    [Fact]
    public void A_local_file_url_with_up_to_three_neighbours_is_valid_and_no_image_is_valid()
    {
        Assert.Null(ContentValidator.ValidateImage(null));
        Assert.Null(ContentValidator.ValidateImage(new SlideImage(Url, [], 1, 0)));
        Assert.Null(ContentValidator.ValidateImage(new SlideImage(Url, [Url, Url, Url], 1, 0)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("C:\\ruta\\imagen.png")]                    // una ruta, no una URL
    [InlineData("https://ejemplo.invalid/a.png")]
    [InlineData("file://servidor/compartida/a.png")]        // red: solo file:/// local
    [InlineData("data:image/png;base64,AAAA")]
    [InlineData("file:///C:/a\u0007.png")]                  // carácter de control
    public void Anything_that_is_not_a_local_file_url_is_rejected_for_the_image_and_for_the_preload(string bad)
    {
        Assert.NotNull(ContentValidator.ValidateImage(new SlideImage(bad, [], 1, 0)));
        Assert.NotNull(ContentValidator.ValidateImage(new SlideImage(Url, [bad], 1, 0)));
    }

    [Fact]
    public void More_than_three_preloads_or_an_absurdly_long_url_is_rejected()
    {
        Assert.NotNull(ContentValidator.ValidateImage(new SlideImage(Url, [Url, Url, Url, Url], 1, 0)));
        Assert.NotNull(ContentValidator.ValidateImage(new SlideImage("file:///" + new string('a', ContentValidator.MaxImageUrlLength), [], 1, 0)));
    }

    [Theory]
    [InlineData(0L, 0)]
    [InlineData(-3L, 0)]
    [InlineData(1L, -1)]
    [InlineData(1L, 10000)]
    public void A_slide_image_must_say_which_presentation_and_which_slide_it_is(long presentationId, int index)
    {
        Assert.NotNull(ContentValidator.ValidateImage(new SlideImage(Url, [], presentationId, index)));
        Assert.Null(ContentValidator.ValidateImage(new SlideImage(Url, [], 7, 99)));
    }

    [Fact]
    public void The_origin_of_a_presentation_slide_is_accepted_and_an_unknown_type_is_still_rejected()
    {
        Assert.Null(ContentValidator.ValidateOrigin(new SlideOrigin(1, 2, SlideOrigin.Presentation, 6)));
        Assert.NotNull(ContentValidator.ValidateOrigin(new SlideOrigin(1, 2, "video", 0)));
        Assert.NotNull(ContentValidator.ValidateOrigin(new SlideOrigin(1, 2, SlideOrigin.Presentation, -1)));
    }

    [Fact]
    public void The_output_state_schema_is_5_and_a_slide_keeps_its_image()
    {
        Assert.Equal(5, OutputState.CurrentSchemaVersion);
        var slide = new Slide("s1", [], TextTheme.Default, new SlideOrigin(1, 2, SlideOrigin.Presentation, 0), new SlideImage(Url, [Url], 1, 0));
        var state = OutputState.Initial.WithSlide(slide, 200);
        Assert.Equal(Url, state.Content.Slide!.Image!.Url);
        Assert.Empty(state.Content.Slide.Blocks);
    }
}
