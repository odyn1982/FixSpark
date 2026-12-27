using FixSpark.Core;

namespace FixSpark.Tests;

public sealed class ColumnWidthsTests
{
    [Theory]
    [InlineData(1600)]
    [InlineData(526)]
    public void Wide_list_keeps_full_columns(double available) =>
        Assert.Equal(new ColumnWidths(140, 96, 110, available - 346), ColumnWidths.Fit(available));

    /// <summary>1366×768 przy 150 % i najwęższe okno: kolumna „Zmiana” nie wychodzi poza listę.</summary>
    [Theory]
    [InlineData(525)]
    [InlineData(465)]
    [InlineData(374)]
    [InlineData(340)]
    [InlineData(315)]
    public void Narrow_list_shrinks_other_columns_first(double available)
    {
        var (program, model, author, title) = ColumnWidths.Fit(available);
        Assert.Equal(available, program + model + author + title, 3);
        Assert.InRange(program, 70, 140);
        Assert.InRange(model, 64, 96);
        Assert.InRange(author, 60, 110);
        Assert.True(title >= Math.Min(180, available - 194));
        Assert.True(title >= 120);
    }

    [Fact]
    public void Tiny_list_keeps_readable_columns() => Assert.Equal(new ColumnWidths(70, 64, 60, 120), ColumnWidths.Fit(10));
}
