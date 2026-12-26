using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace FixSpark.Core;

/// <summary>Wiersz listy. Przy odświeżaniu zostaje ten sam obiekt, więc zaznaczenie się nie gubi.</summary>
public sealed class IssueRow : ObservableObject
{
    private AppConfig? _config;

    internal IssueRow(IssueData data, AppConfig config, DateTimeOffset now, TimeZoneInfo zone)
    {
        Data = data;
        Issue = null!;
        Program = Updated = "";
        Update(data, config, now, zone);
    }

    public IssueItem Issue { get; private set; }

    public string Number => $"#{Issue.Number}";

    public string Program { get; private set; }

    public string? Kind => Issue.Kind;

    public string Title => Issue.Title;

    public string Status => IssueStatuses.Name(Issue.Status);

    public string? AiModel => Issue.AiModel;

    public string Author => Issue.Author;

    /// <summary>Kiedy ostatnio coś się zmieniło, np. „dziś 14:10”.</summary>
    public string Updated { get; private set; }

    /// <summary>Tak nazywa wiersz czytnik ekranu.</summary>
    public override string ToString() => string.Join(", ", new[] { Number, Title, Status, Kind, Program }.Where(text => !string.IsNullOrEmpty(text)));

    internal IssueData Data { get; private set; }

    /// <summary>Numer ostatniej zmiany zrobionej w tym programie; wczytywanie zaczęte wcześniej jej nie cofa.</summary>
    internal long Change { get; set; }

    /// <summary>Wysłane stąd przed chwilą i GitHub nie pokazał go jeszcze na liście. To nie znaczy, że go nie ma.</summary>
    internal bool IsUnlisted { get; set; }

    internal void Update(IssueData data, AppConfig config, DateTimeOffset now, TimeZoneInfo zone)
    {
        var updated = Dates.Near(data.UpdatedAt, now, zone);
        if (ReferenceEquals(data, Data) && ReferenceEquals(config.Programs, _config?.Programs) && ReferenceEquals(config.AiModels, _config?.AiModels))
        {
            if (updated != Updated)
            {
                Updated = updated;
                OnPropertyChanged(nameof(Updated));
            }

            return;
        }

        (Data, _config, Updated) = (data, config, updated);
        Issue = IssueItem.From(data, config);
        Program = config.Programs.FirstOrDefault(program => program.Id == Issue.ProgramId)?.Name ?? IssueListViewModel.NoProgram;
        OnPropertyChanged(string.Empty);
    }
}

/// <summary>Daty po polsku, niezależnie od ustawień Windows.</summary>
internal static class Dates
{
    public static string Full(DateTimeOffset at, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(at, zone).ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);

    public static string Near(DateTimeOffset at, DateTimeOffset now, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(at, zone);
        var days = (TimeZoneInfo.ConvertTime(now, zone).Date - local.Date).Days;
        return days switch
        {
            0 => "dziś " + local.ToString("HH:mm", CultureInfo.InvariantCulture),
            1 => "wczoraj " + local.ToString("HH:mm", CultureInfo.InvariantCulture),
            _ => local.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
        };
    }
}
