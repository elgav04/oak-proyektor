using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

/// <summary>Imagenes SINTETICAS (degradados, ondas y ruido): nada de terceros. Se codifican con el codificador de Windows (WinRT).</summary>
static class ImageGen
{
    public static async Task<byte[]> EncodeAsync(int w, int h, int seed, bool jpeg, float quality = 0.85f)
    {
        var px = new byte[checked(w * h * 4)];
        Parallel.For(0, h, y =>
        {
            uint s = (uint)(seed * 2654435761u + y * 40503u + 1);
            double fy = y / (double)h;
            for (int x = 0; x < w; x++)
            {
                s ^= s << 13; s ^= s >> 17; s ^= s << 5;
                double fx = x / (double)w;
                int noise = (int)(s % 17) - 8;
                int i = (y * w + x) * 4;
                px[i] = (byte)Math.Clamp(128 + 100 * Math.Sin(fx * 7 + seed) + noise, 0, 255);
                px[i + 1] = (byte)Math.Clamp(128 + 100 * Math.Cos(fy * 5 + seed * 0.7) + noise, 0, 255);
                px[i + 2] = (byte)Math.Clamp(60 + 190 * fx * fy + 40 * Math.Sin((fx + fy) * 20) + noise, 0, 255);
                px[i + 3] = 255;
            }
        });
        using var ms = new InMemoryRandomAccessStream();
        BitmapEncoder enc;
        if (jpeg)
        {
            var props = new BitmapPropertySet { { "ImageQuality", new BitmapTypedValue(quality, PropertyType.Single) } };
            enc = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, ms, props);
        }
        else enc = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, ms);
        enc.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)w, (uint)h, 96, 96, px);
        await enc.FlushAsync();
        var bytes = new byte[ms.Size];
        ms.Seek(0);
        await ms.ReadAsync(bytes.AsBuffer(), (uint)ms.Size, InputStreamOptions.None);
        return bytes;
    }
}
