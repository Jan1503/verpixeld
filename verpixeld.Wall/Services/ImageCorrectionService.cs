using SkiaSharp;
using verpixeld.Configuration;

namespace verpixeld.Services;

/// <summary>
///     Global, live-adjustable image correction shared by ALL output modes. Applied once per frame in the
///     render loop to the composed BGRA bitmap (in place), so network, gpio/hardware, hdmi, spi and the web
///     preview all see the same corrected picture. Rebuilt on demand (gamma / contrast / brightness / white
///     balance) and swapped by reference so the render thread never reads a half-written table.
///     Identity settings disable the path entirely (zero per-pixel cost).
/// </summary>
public sealed class ImageCorrectionService
{
    private readonly object _lock = new();
    private byte[] _lutR = BuildIdentity();
    private byte[] _lutG = BuildIdentity();
    private byte[] _lutB = BuildIdentity();
    private volatile bool _active;

    public string Curve { get; private set; } = "none";
    public double Gamma { get; private set; } = 2.2;
    public double Contrast { get; private set; } = 1.0;
    public double Brightness { get; private set; } = 1.0;
    public double GainR { get; private set; } = 1.0;
    public double GainG { get; private set; } = 1.0;
    public double GainB { get; private set; } = 1.0;

    /// <summary>Colour temperature shift (Kelvin). <see cref="NeutralKelvin" /> = unchanged.</summary>
    public int Kelvin { get; private set; } = NeutralKelvin;

    /// <summary>Gains actually applied: <see cref="GainR" /> etc. times the colour temperature factor.</summary>
    public double EffectiveGainR { get; private set; } = 1.0;
    public double EffectiveGainG { get; private set; } = 1.0;
    public double EffectiveGainB { get; private set; } = 1.0;

    public const int NeutralKelvin = 6500;
    public const int MinKelvin = 2700;
    public const int MaxKelvin = 10000;

    /// <summary>Whether a non-identity correction is currently applied.</summary>
    public bool Active => _active;

    /// <summary>Raised whenever the settings change, so renderers that bake the correction into their own
    ///     (higher-depth) pipeline (e.g. the network path) can rebuild their LUT live.</summary>
    public event Action<ImageCorrectionService>? Changed;

    public ImageCorrectionService(ImageCorrectionOptions o)
    {
        ArgumentNullException.ThrowIfNull(o);
        Set(o.Curve, o.Gamma, o.Contrast, o.Brightness, o.GainR, o.GainG, o.GainB, o.Kelvin);
    }

    /// <summary>Update the correction at runtime (live, no restart). Thread-safe w.r.t. the render thread.</summary>
    public void Set(string curve, double gamma, double contrast, double brightness,
                    double gainR, double gainG, double gainB, int kelvin = NeutralKelvin)
    {
        Curve = string.IsNullOrWhiteSpace(curve) ? "none" : curve.Trim().ToLowerInvariant();
        Gamma = gamma <= 0 ? 2.2 : gamma;
        Contrast = contrast <= 0 ? 1.0 : contrast;
        Brightness = Math.Clamp(brightness <= 0 ? 1.0 : brightness, 0.0, 4.0);
        GainR = Math.Clamp(gainR, 0.0, 4.0);
        GainG = Math.Clamp(gainG, 0.0, 4.0);
        GainB = Math.Clamp(gainB, 0.0, 4.0);
        Kelvin = kelvin <= 0 ? NeutralKelvin : Math.Clamp(kelvin, MinKelvin, MaxKelvin);
        var (tr, tg, tb) = TemperatureFactors(Kelvin);
        EffectiveGainR = GainR * tr;
        EffectiveGainG = GainG * tg;
        EffectiveGainB = GainB * tb;

        var r = BuildLut(EffectiveGainR);
        var g = BuildLut(EffectiveGainG);
        var b = BuildLut(EffectiveGainB);
        lock (_lock) { _lutR = r; _lutG = g; _lutB = b; }

        _active = !(Curve == "none"
                    && Math.Abs(Contrast - 1.0) < 1e-6
                    && Math.Abs(Brightness - 1.0) < 1e-6
                    && Math.Abs(EffectiveGainR - 1.0) < 1e-6
                    && Math.Abs(EffectiveGainG - 1.0) < 1e-6
                    && Math.Abs(EffectiveGainB - 1.0) < 1e-6);

        Changed?.Invoke(this);
    }

    /// <summary>Apply the correction to a BGRA8888 bitmap in place. No-op when identity.</summary>
    public unsafe void Apply(SKBitmap bitmap)
    {
        if (!_active) return;
        var pixels = bitmap.GetPixels();
        if (pixels == IntPtr.Zero) return;

        byte[] lr, lg, lb;
        lock (_lock) { lr = _lutR; lg = _lutG; lb = _lutB; }

        var total = bitmap.Width * bitmap.Height * 4;
        var p = (byte*)pixels.ToPointer();
        // SKBitmap is BGRA8888: [0]=B [1]=G [2]=R [3]=A (alpha untouched).
        for (var i = 0; i < total; i += 4)
        {
            p[i] = lb[p[i]];
            p[i + 1] = lg[p[i + 1]];
            p[i + 2] = lr[p[i + 2]];
        }
    }

    private byte[] BuildLut(double gain)
    {
        var scale = gain * Brightness;
        var lut = new byte[256];
        for (var i = 0; i < 256; i++)
        {
            double y = Curve switch
            {
                "gamma" => Math.Pow(i / 255.0, Gamma),
                "cie1931" => CieLuminance(i / 255.0 * 100.0),
                _ => i / 255.0
            };
            y = (y - 0.5) * Contrast + 0.5;
            if (y < 0) y = 0; else if (y > 1) y = 1;
            lut[i] = (byte)Math.Clamp(Math.Round(y * scale * 255.0), 0, 255);
        }
        return lut;
    }

    /// <summary>
    ///     Per-channel factors that move the white point from 6500 K to <paramref name="kelvin" />: the
    ///     black-body colour at that temperature divided by the one at 6500 K (Tanner Helland's fit), scaled so
    ///     the largest factor is 1. 6500 K gives exactly 1/1/1.
    /// </summary>
    public static (double R, double G, double B) TemperatureFactors(int kelvin)
    {
        if (kelvin == NeutralKelvin) return (1, 1, 1);
        var (r, g, b) = BlackBody(kelvin);
        var (nr, ng, nb) = BlackBody(NeutralKelvin);
        double fr = r / nr, fg = g / ng, fb = b / nb;
        var max = Math.Max(fr, Math.Max(fg, fb));
        return (fr / max, fg / max, fb / max);
    }

    private static (double R, double G, double B) BlackBody(int kelvin)
    {
        var t = kelvin / 100.0;
        var r = t <= 66 ? 255 : 329.698727446 * Math.Pow(t - 60, -0.1332047592);
        var g = t <= 66 ? 99.4708025861 * Math.Log(t) - 161.1195681661 : 288.1221695283 * Math.Pow(t - 60, -0.0755148492);
        var b = t >= 66 ? 255 : t <= 19 ? 0 : 138.5177312231 * Math.Log(t - 10) - 305.0447927307;
        return (Math.Clamp(r, 1, 255), Math.Clamp(g, 1, 255), Math.Clamp(b, 1, 255));
    }

    private static double CieLuminance(double l) =>
        l <= 8.0 ? l / 903.3 : Math.Pow((l + 16.0) / 116.0, 3.0);

    private static byte[] BuildIdentity()
    {
        var lut = new byte[256];
        for (var v = 0; v < 256; v++) lut[v] = (byte)v;
        return lut;
    }
}
