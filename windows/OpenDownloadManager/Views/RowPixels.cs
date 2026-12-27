using System;

namespace OpenDownloadManager.Views;

/// <summary>
/// Draws the images behind <see cref="RowFill"/>'s dot-matrix and acrylic looks, as premultiplied
/// BGRA at the screen's real pixel size. Plain arithmetic with no window needed, so the looks can
/// also be drawn to a file to compare them.
/// </summary>
public static class RowPixels
{
    /// <summary>The acrylic look's pixels; see RowFill.AcrylicImage for what it shows.</summary>
    public static byte[] Acrylic(byte red, byte green, byte blue, int w, int h, double scale, double strength, bool line, bool dark)
    {
        var edge = Math.Max(1, (int)Math.Round(scale));

        var pixels = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var g = (uint)(x * 73856093) ^ (uint)(y * 19349663);
                g ^= g >> 13; g *= 0x5bd1e995; g ^= g >> 15;
                var grain = g % 1000 / 500.0 - 1;

                var white = grain * (line ? 0.05 : dark ? 0.06 : 0.10);
                var alpha = strength + grain * (line ? 0 : dark ? 0.014 : 0.018);
                if (y < edge)
                {
                    white = line ? 0.5 : dark ? 0.55 : 0.85;
                    alpha = line ? strength : Math.Max(alpha, dark ? 0.36 : 0.8);
                }
                alpha = Math.Clamp(alpha, 0, 1);
                byte Channel(byte value) => (byte)(alpha * Math.Clamp(white >= 0 ? value + (255 - value) * white : value * (1 + white), 0, 255));
                var i = (y * w + x) * 4;
                pixels[i] = Channel(blue); pixels[i + 1] = Channel(green); pixels[i + 2] = Channel(red); pixels[i + 3] = (byte)(alpha * 255);
            }
        }
        return pixels;
    }
}
