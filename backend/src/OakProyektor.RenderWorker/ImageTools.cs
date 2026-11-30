using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace OakProyektor.RenderWorker;

/// <summary>Imágenes con los codificadores de Windows (WinRT): recodificar a JPEG lo que pasa del límite, miniaturas y la imagen gris que sustituye a una página que no se pudo convertir.</summary>
internal static class ImageTools
{
    public const int ThumbLongSide = 320;
    public const double JpegQuality = 0.92;

    public static async Task<byte[]> ReadAllAsync(IRandomAccessStream stream)
    {
        var bytes = new byte[stream.Size];
        stream.Seek(0);
        await stream.ReadAsync(bytes.AsBuffer(), (uint)stream.Size, InputStreamOptions.None);
        return bytes;
    }

    public static async Task<(int Width, int Height)> DimensionsAsync(string path)
    {
        var file = await StorageFile.GetFileFromPathAsync(path);
        using var stream = await file.OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        return ((int)decoder.PixelWidth, (int)decoder.PixelHeight);
    }

    /// <summary>Si el PNG pesa más de <paramref name="limitBytes"/> lo recodifica a JPEG (calidad 92) y borra el PNG. Devuelve el archivo final.</summary>
    public static async Task<string> RecodeIfLargeAsync(string pngPath, long limitBytes)
    {
        if (new FileInfo(pngPath).Length <= limitBytes) return pngPath;
        var jpgPath = Path.ChangeExtension(pngPath, ".jpg");
        var file = await StorageFile.GetFileFromPathAsync(pngPath);
        byte[] pixels; uint w, h;
        using (var stream = await file.OpenReadAsync())
        {
            var decoder = await BitmapDecoder.CreateAsync(stream);
            w = decoder.PixelWidth; h = decoder.PixelHeight;
            pixels = (await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, new BitmapTransform(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage)).DetachPixelData();
        }
        await File.WriteAllBytesAsync(jpgPath, await EncodeJpegAsync(pixels, w, h));
        File.Delete(pngPath);
        return jpgPath;
    }

    public static async Task MakeThumbnailAsync(string sourcePath, string thumbPath)
    {
        var file = await StorageFile.GetFileFromPathAsync(sourcePath);
        using var stream = await file.OpenReadAsync();
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var scale = ThumbLongSide / (double)Math.Max(decoder.PixelWidth, decoder.PixelHeight);
        var w = Math.Max(1u, (uint)Math.Round(decoder.PixelWidth * Math.Min(1.0, scale)));
        var h = Math.Max(1u, (uint)Math.Round(decoder.PixelHeight * Math.Min(1.0, scale)));
        var transform = new BitmapTransform { ScaledWidth = w, ScaledHeight = h, InterpolationMode = BitmapInterpolationMode.Fant };
        var pixels = (await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage)).DetachPixelData();
        await File.WriteAllBytesAsync(thumbPath, await EncodeJpegAsync(pixels, w, h, 0.85));
    }

    /// <summary>La imagen gris (PNG) que ocupa el lugar de una página que no se pudo convertir: el resto de la presentación se importa igual.</summary>
    public static async Task WriteGrayPlaceholderAsync(string pngPath, int width, int height)
    {
        var pixels = new byte[checked(width * height * 4)];
        Array.Fill(pixels, (byte)0x80);
        using var ms = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, ms);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)width, (uint)height, 96, 96, pixels);
        await encoder.FlushAsync();
        await File.WriteAllBytesAsync(pngPath, await ReadAllAsync(ms));
    }

    private static async Task<byte[]> EncodeJpegAsync(byte[] bgra, uint w, uint h, double quality = JpegQuality)
    {
        using var ms = new InMemoryRandomAccessStream();
        var props = new BitmapPropertySet { { "ImageQuality", new BitmapTypedValue((float)quality, PropertyType.Single) } };
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, ms, props);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, w, h, 96, 96, bgra);
        await encoder.FlushAsync();
        return await ReadAllAsync(ms);
    }
}
