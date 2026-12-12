namespace verpixeld.Contracts;

/// <summary>The widths of the wall picture RGB565 boards take.</summary>
public static class PanelWidths
{
    public static int Normalize(int width) => width switch { <= 160 => 160, <= 240 => 240, _ => 480 };

    /// <summary>0 stays 0 (automatic).</summary>
    public static int NormalizeSetting(int width) => width <= 0 ? 0 : Normalize(width);
}
