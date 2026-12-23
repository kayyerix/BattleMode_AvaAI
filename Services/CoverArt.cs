using System;
using System.IO;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BattleMode.Services;

/// <summary>Album cover (from the MP3 tag, or a .jpg next to the song) and its main color.</summary>
public static class CoverArt
{
    public static BitmapSource? Load(string song)
    {
        try
        {
            var data = FromTag(song);
            if (data == null)
            {
                var folder = Path.GetDirectoryName(song)!;
                foreach (var file in new[] { Path.ChangeExtension(song, ".jpg"), Path.Combine(folder, "cover.jpg") })
                    if (File.Exists(file)) { data = File.ReadAllBytes(file); break; }
            }
            if (data == null) return null;

            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 200;
            image.StreamSource = new MemoryStream(data);
            image.EndInit();
            return image;
        }
        catch (Exception ex)
        {
            Logger.Warn("Cover art could not be read: " + ex.Message);
            return null;
        }
    }

    // ID3v2.3 / 2.4: find the APIC (attached picture) frame.
    private static byte[]? FromTag(string song)
    {
        using var reader = new BinaryReader(File.OpenRead(song));
        var header = reader.ReadBytes(10);
        if (header.Length < 10 || Encoding.ASCII.GetString(header, 0, 3) != "ID3" || header[3] < 3) return null;

        long end = 10 + Number(header, 6, 7);
        while (reader.BaseStream.Position + 10 < end)
        {
            var frame = reader.ReadBytes(10);
            if (frame[0] == 0) break;
            int size = Number(frame, 4, header[3] == 4 ? 7 : 8);
            if (size <= 0 || size > end) break;
            if (Encoding.ASCII.GetString(frame, 0, 4) != "APIC")
            {
                reader.BaseStream.Seek(size, SeekOrigin.Current);
                continue;
            }

            var body = reader.ReadBytes(size);
            bool wide = body[0] == 1 || body[0] == 2;      // UTF-16 description
            int i = Array.IndexOf(body, (byte)0, 1) + 2;   // skip MIME type and picture type
            if (wide) { while (body[i] != 0 || body[i + 1] != 0) i += 2; i += 2; }
            else i = Array.IndexOf(body, (byte)0, i) + 1;
            return body[i..];
        }
        return null;
    }

    private static int Number(byte[] b, int start, int bits) =>
        (b[start] << (3 * bits)) | (b[start + 1] << (2 * bits)) | (b[start + 2] << bits) | b[start + 3];

    /// <summary>Most colorful tone of the picture, brightened so it glows on a dark background.</summary>
    public static Color MainColor(BitmapSource image)
    {
        var bgra = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[bgra.PixelWidth * bgra.PixelHeight * 4];
        bgra.CopyPixels(pixels, bgra.PixelWidth * 4, 0);

        double r = 0, g = 0, b = 0, total = 0;
        for (int i = 0; i < pixels.Length; i += 16)
        {
            int max = Math.Max(pixels[i], Math.Max(pixels[i + 1], pixels[i + 2]));
            int min = Math.Min(pixels[i], Math.Min(pixels[i + 1], pixels[i + 2]));
            double weight = (double)(max - min) * (max - min);
            b += pixels[i] * weight; g += pixels[i + 1] * weight; r += pixels[i + 2] * weight;
            total += weight;
        }
        if (total == 0) return Color.FromRgb(0x5E, 0xE6, 0xD0);
        double scale = 255 / Math.Max(1, Math.Max(r, Math.Max(g, b)) / total);
        return Color.FromRgb((byte)(r / total * scale), (byte)(g / total * scale), (byte)(b / total * scale));
    }
}
