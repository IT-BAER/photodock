using SkiaSharp;

namespace Photodock.Core.Editing;

/// <summary>Light, colour, filter and vignette, applied in place.</summary>
internal static class ColorPass
{
    private const float LumaR = 0.2126f, LumaG = 0.7152f, LumaB = 0.0722f;

    /// <summary>A filter is a set of slider values plus an optional tone and lifted blacks.</summary>
    private readonly record struct Look(Adjustments Sliders, float Red = 1, float Green = 1, float Blue = 1, float Lift = 0);

    private static Look LookOf(PhotoFilter filter) => filter switch
    {
        PhotoFilter.Vivid => new(new Adjustments { Contrast = 20, Saturation = 35 }),
        PhotoFilter.Warm => new(new Adjustments { Warmth = 35, Saturation = 10, Exposure = 5 }),
        PhotoFilter.Cool => new(new Adjustments { Warmth = -35, Contrast = 8 }),
        PhotoFilter.Faded => new(new Adjustments { Contrast = -15, Saturation = -25 }, Lift: 0.08f),
        PhotoFilter.BlackWhite => new(new Adjustments { Saturation = -100, Contrast = 10 }),
        PhotoFilter.Noir => new(new Adjustments { Saturation = -100, Contrast = 55, Vignette = 35 }),
        PhotoFilter.Sepia => new(new Adjustments { Saturation = -100 }, Red: 1.08f, Green: 0.95f, Blue: 0.76f),
        _ => new(new Adjustments()),
    };

    public static unsafe void Apply(SKBitmap photo, Adjustments sliders, PhotoFilter filter)
    {
        if (filter == PhotoFilter.None && sliders == new Adjustments()) return;
        var look = LookOf(filter);
        float Value(Func<Adjustments, double> slider) => (float)Math.Clamp(slider(sliders) + slider(look.Sliders), -100, 100) / 100;

        var exposure = MathF.Pow(2, Value(a => a.Exposure) * 2);
        var warmth = Value(a => a.Warmth);
        var tint = Value(a => a.Tint);
        var brightness = Value(a => a.Brightness);
        var contrast = Value(a => a.Contrast);
        var red = Curve(exposure * (1 + 0.35f * warmth) * (1 + 0.1f * tint), brightness, contrast);
        var green = Curve(exposure * (1 - 0.3f * tint), brightness, contrast);
        var blue = Curve(exposure * (1 - 0.35f * warmth) * (1 + 0.1f * tint), brightness, contrast);
        var highlights = Value(a => a.Highlights) * 0.18f;
        var shadows = Value(a => a.Shadows);
        if (shadows < 0) shadows *= 0.6f;
        var saturation = 1 + Value(a => a.Saturation);
        var vignette = Value(a => a.Vignette);
        vignette *= vignette > 0 ? 0.75f : 0.5f;

        int width = photo.Width, height = photo.Height, stride = photo.RowBytes;
        var pixels = (byte*)photo.GetPixels();
        Parallel.For(0, height, y =>
        {
            var p = pixels + (long)y * stride;
            var dy = (2 * y + 1f) / height - 1;
            for (var x = 0; x < width; x++, p += 4)
            {
                int alpha = p[3];
                if (alpha == 0) continue;
                float b, g, r;
                if (alpha == 255) (b, g, r) = (blue[p[0]], green[p[1]], red[p[2]]);
                else (b, g, r) = (blue[Math.Min(255, p[0] * 255 / alpha)], green[Math.Min(255, p[1] * 255 / alpha)], red[Math.Min(255, p[2] * 255 / alpha)]);

                var luma = LumaR * r + LumaG * g + LumaB * b;
                if (highlights != 0 || shadows != 0)
                {
                    var dark = Math.Max(0, 1 - luma / 0.7f);
                    var bright = Math.Clamp((luma - 0.4f) / 0.6f, 0, 1);
                    var gain = 1 + shadows * dark * dark + highlights * bright * bright;
                    r *= gain; g *= gain; b *= gain; luma *= gain;
                }
                r = (luma + (r - luma) * saturation) * look.Red;
                g = (luma + (g - luma) * saturation) * look.Green;
                b = (luma + (b - luma) * saturation) * look.Blue;
                if (vignette != 0)
                {
                    var dx = (2 * x + 1f) / width - 1;
                    // 0 in the middle, 1 in the corners of the cropped photo.
                    var t = Math.Clamp((MathF.Sqrt((dx * dx + dy * dy) / 2) - 0.2f) / 0.8f, 0, 1);
                    var shade = 1 - vignette * t * t * (3 - 2 * t);
                    r *= shade; g *= shade; b *= shade;
                }
                p[2] = Byte(look.Lift + r * (1 - look.Lift), alpha);
                p[1] = Byte(look.Lift + g * (1 - look.Lift), alpha);
                p[0] = Byte(look.Lift + b * (1 - look.Lift), alpha);
            }
        });
    }

    private static byte Byte(float value, int alpha) => (byte)(Math.Clamp(value, 0, 1) * alpha + 0.5f);

    /// <summary>Per-channel curve: gain in linear light, brightness as gamma, contrast as an S-curve around the middle.</summary>
    private static float[] Curve(float gain, float brightness, float contrast)
    {
        var gamma = MathF.Pow(2, -brightness);
        var curve = new float[256];
        for (var i = 0; i < 256; i++)
        {
            var v = i / 255f;
            if (gain != 1)
            {
                var linear = Math.Min(1, gain * (v <= 0.04045f ? v / 12.92f : MathF.Pow((v + 0.055f) / 1.055f, 2.4f)));
                v = linear <= 0.0031308f ? linear * 12.92f : 1.055f * MathF.Pow(linear, 1 / 2.4f) - 0.055f;
            }
            if (gamma != 1) v = MathF.Pow(v, gamma);
            v += contrast >= 0 ? contrast * (v * v * (3 - 2 * v) - v) : -contrast * 0.6f * (0.5f - v);
            curve[i] = v;
        }
        return curve;
    }
}
