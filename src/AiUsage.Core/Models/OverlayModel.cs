namespace AiUsage.Core;

public sealed class OverlaySchema
{
    public int ColumnCount { get; init; } = 6;
    public string[] MinRefs { get; init; } = Array.Empty<string>();
    public int PadLeft { get; init; } = 12;
    public int PadRight { get; init; } = 14;
    public int ColumnGap { get; init; } = 10;
    public int MinColumnWidth { get; init; } = 18;
    public int RowPadding { get; init; } = 16;
    public int TopPadding { get; init; } = 8;

    public static OverlaySchema AiUsage { get; } = new()
    {
        ColumnCount = 6,
        MinRefs = new[]
        {
            "ORCA",
            "999 req",
            "999h 59m",
            "999.9k\u2192999.9k",
            "C 100%",
            "A$999.99",
        },
    };

    /// <summary>Schema theo các chỉ số đang bật: 1 cột nhãn + mỗi chỉ số 1 cột.</summary>
    public static OverlaySchema For(MetricsSettings m)
    {
        var refs = new List<string> { "ORCA" };
        if (m.Requests) refs.Add("999 req");
        if (m.LastAge) refs.Add("999h 59m");
        if (m.Tokens) refs.Add("999.9k\u2192999.9k");
        if (m.Cache) refs.Add("C 100%");
        if (m.Cost) refs.Add("A$999.99");
        return new() { ColumnCount = refs.Count, MinRefs = refs.ToArray() };
    }
}

public sealed class OverlayCell
{
    public string Text { get; set; } = "";
    public int Argb { get; set; } = unchecked((int)0xFFE6EBF0);
    public bool Empty { get; set; }
    public int ColSpan { get; set; } = 1;

    public static OverlayCell Blank() => new() { Empty = true };

    public static OverlayCell Of(string text, int argb, int colSpan = 1) =>
        new() { Text = text, Argb = argb, ColSpan = Math.Max(1, colSpan) };

    public static OverlayCell Separator() => new() { Empty = true };
}

public sealed class OverlayRow
{
    public List<OverlayCell> Cells { get; } = new();

    public OverlayRow Add(OverlayCell cell)
    {
        Cells.Add(cell);
        return this;
    }

    public OverlayRow Pad(int columnCount)
    {
        int used = Cells.Sum(c => Math.Max(1, c.ColSpan));
        while (used < columnCount)
        {
            Cells.Add(OverlayCell.Blank());
            used++;
        }
        return this;
    }
}

public static class OverlayPalette
{
    public const int Green = unchecked((int)0xFF22C55E);
    public const int Yellow = unchecked((int)0xFFEAB308);
    public const int Orange = unchecked((int)0xFFF97316);
    public const int Red = unchecked((int)0xFFEF4444);
    public const int Gray = unchecked((int)0xFF94A3B8);
    public const int Dim = unchecked((int)0xFF64748B);
    public const int White = unchecked((int)0xFFE6EBF0);
    public const int Teal = unchecked((int)0xFF4ECCA3);
    public const int Cyan = unchecked((int)0xFF38BDF8);
    public const int AccentFlash = unchecked((int)0xFF7DD3FC);
}
