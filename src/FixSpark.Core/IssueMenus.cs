using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;

namespace FixSpark.Core;

/// <summary>Pozycja menu.</summary>
public sealed record MenuChoice(string Name, bool IsChecked, ICommand Command)
{
    /// <summary>W menu pojedyncze „_” oznacza literę skrótu, więc w nazwie musi być podwójne.</summary>
    public string MenuText => MenuNames.Escape(Name);

    /// <summary>Tak nazywa pozycję czytnik ekranu.</summary>
    public override string ToString() => Name;
}

/// <summary>Menu zmiany jednej rzeczy w zaznaczonych zgłoszeniach, np. „Status: Nowe”.</summary>
public sealed partial class ActionMenu : ObservableObject
{
    [ObservableProperty]
    public partial string Header { get; private set; } = "";

    [ObservableProperty]
    public partial IReadOnlyList<MenuChoice> Choices { get; private set; } = [];

    /// <summary>Podmienia pozycje tylko wtedy, gdy są inne, żeby odświeżenie nie zamknęło otwartego menu.</summary>
    internal void Set(string header, IEnumerable<MenuChoice> choices)
    {
        Header = MenuNames.Escape(header);
        var next = choices.ToList();
        if (!next.Select(choice => (choice.Name, choice.IsChecked)).SequenceEqual(Choices.Select(choice => (choice.Name, choice.IsChecked))))
        {
            Choices = next;
        }
    }
}

/// <summary>Jedna wartość w filtrze.</summary>
public sealed partial class FilterChoice(string value, string name, bool isChecked, Action changed) : ObservableObject
{
    private bool _isChecked = isChecked;

    public string Name { get; } = name;

    public string MenuText => MenuNames.Escape(Name);

    /// <summary>Tak nazywa pozycję czytnik ekranu.</summary>
    public override string ToString() => Name;

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (SetProperty(ref _isChecked, value))
            {
                changed();
            }
        }
    }

    internal string Value { get; } = value;

    /// <summary>Zmiana z programu, a nie od osoby.</summary>
    internal void Show(bool isChecked) => SetProperty(ref _isChecked, isChecked, nameof(IsChecked));
}

/// <summary>Filtr z kilkoma wartościami do zaznaczenia. Nic nie zaznaczone = wszystkie.</summary>
/// <param name="allText">Co pokazać, gdy nic nie jest zaznaczone, np. „Wszystkie”; null = sama nazwa.</param>
public sealed partial class FilterMenu(string title, Action changed, string? allText = null) : ObservableObject
{
    private List<string> _chosen = [];

    [ObservableProperty]
    public partial IReadOnlyList<FilterChoice> Choices { get; private set; } = [];

    public string Header => MenuNames.Escape(_chosen.Count switch
    {
        0 => allText is null ? title : $"{title}: {allText}",
        1 => $"{title}: {ShortName(_chosen[0])}",
        _ => $"{title} ({_chosen.Count})",
    });

    /// <summary>Filtr coś ukrywa; okno go wyróżnia.</summary>
    public bool IsUsed => _chosen.Count > 0;

    internal IReadOnlyList<string> Chosen => _chosen;

    internal void SetChosen(IEnumerable<string> values)
    {
        _chosen = [.. values];
        foreach (var choice in Choices)
        {
            choice.Show(IsChosen(choice.Value));
        }

        Notify();
    }

    /// <param name="keepChosen">Zaznaczona wartość, której nie ma na liście, zostaje na niej, żeby dało się ją odznaczyć.</param>
    internal void SetValues(IEnumerable<(string Value, string Name)> values, bool keepChosen = true)
    {
        var next = values.DistinctBy(item => item.Value, StringComparer.OrdinalIgnoreCase).ToList();
        if (keepChosen)
        {
            next.AddRange(_chosen.Where(value => !next.Exists(item => IssueItem.IsSame(item.Value, value))).ToList().Select(value => (value, NameOf(value))));
        }
        else
        {
            _chosen.RemoveAll(value => !next.Exists(item => IssueItem.IsSame(item.Value, value)));
        }

        if (!next.SequenceEqual(Choices.Select(choice => (choice.Value, choice.Name))))
        {
            Choices = [.. next.Select(item => new FilterChoice(item.Value, item.Name, IsChosen(item.Value), OnChecked))];
        }

        Notify();
    }

    private static string NameOf(string value) => value.Length == 0 ? ReportViewModel.None : value;

    private bool IsChosen(string value) => _chosen.Contains(value, StringComparer.OrdinalIgnoreCase);

    private string ShortName(string value)
    {
        var name = Choices.FirstOrDefault(choice => IssueItem.IsSame(choice.Value, value))?.Name ?? NameOf(value);
        return name.Length <= 24 ? name : ReportText.Cut(name, 23).TrimEnd() + "…";
    }

    private void OnChecked()
    {
        _chosen = [.. Choices.Where(choice => choice.IsChecked).Select(choice => choice.Value)];
        Notify();
        changed();
    }

    private void Notify()
    {
        OnPropertyChanged(nameof(Header));
        OnPropertyChanged(nameof(IsUsed));
    }
}

internal static class MenuNames
{
    public static string Escape(string name) => name.Replace("_", "__");
}
