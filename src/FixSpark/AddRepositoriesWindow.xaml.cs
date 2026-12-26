using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FixSpark.Core;

namespace FixSpark;

/// <summary>Okno „Dodaj z GitHuba”. Token idzie tylko z pola hasła do ViewModelu.</summary>
public partial class AddRepositoriesWindow : Window
{
    private readonly AddRepositoriesViewModel _repositories;

    public AddRepositoriesWindow(AddRepositoriesViewModel repositories)
    {
        InitializeComponent();
        this.FitToScreen();
        DataContext = _repositories = repositories;
        repositories.CloseRequested += Close;
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        TokenBox.Focus();
        await _repositories.StartAsync();
    }

    /// <summary>Zamknięcie przerywa pobieranie i usuwa token z pola.</summary>
    private void OnClosed(object? sender, EventArgs e)
    {
        _repositories.CloseRequested -= Close;
        _repositories.Dispose();
        TokenBox.PasswordChanged -= OnTokenChanged;
        TokenBox.Clear();
    }

    /// <summary>31 to marginesy góra i dół oraz piksel zapasu, żeby zaokrąglenia nie włączały paska przewijania.</summary>
    private void OnScrollSizeChanged(object sender, SizeChangedEventArgs e) =>
        List.Height = Math.Max(160, Math.Floor(Scroll.ActualHeight - Fields.ActualHeight - Hints.ActualHeight - 31));

    private void OnTokenChanged(object sender, RoutedEventArgs e) => _repositories.Enter(TokenBox.Password);

    /// <summary>Pole wyboru zabiera kliknięcie, a spacja ma potem działać na klikniętym wierszu.</summary>
    private void OnListMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement((ListBox)sender, source) is ListBoxItem line)
        {
            line.IsSelected = true;
            line.Focus();
        }
    }

    private void OnListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space && ((ListBox)sender).SelectedItem is RepositoryRow row)
        {
            e.Handled = true;
            row.IsSelected = !row.IsSelected;
        }
    }
}
