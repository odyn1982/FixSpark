namespace FixSpark.Core;

/// <summary>Kolumny listy, które dzielą się tym, co zostaje po „Nr”, „Rodzaj”, „Status” i „Zmiana”.</summary>
public sealed record ColumnWidths(double Program, double AiModel, double Author, double Title)
{
    private const double GoodTitle = 180;

    private static readonly ColumnWidths Full = new(140, 96, 110, GoodTitle);
    private static readonly ColumnWidths Least = new(70, 64, 60, 120);

    /// <summary>Najpierw zwężają się nazwy, a tytuł dopiero, gdy one nie mogą już bardziej.</summary>
    public static ColumnWidths Fit(double available)
    {
        var (full, least) = (Full.Program + Full.AiModel + Full.Author, Least.Program + Least.AiModel + Least.Author);
        var share = Math.Clamp((available - GoodTitle - least) / (full - least), 0, 1);
        double Between(double from, double to) => from + ((to - from) * share);

        var others = least + ((full - least) * share);
        return new(
            Between(Least.Program, Full.Program), Between(Least.AiModel, Full.AiModel), Between(Least.Author, Full.Author),
            Math.Max(Least.Title, available - others));
    }
}
