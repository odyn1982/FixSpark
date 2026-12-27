using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using FixSpark.Core;

namespace FixSpark;

/// <summary>Okno ustawień. Tokeny idą tylko w jedną stronę: z pola hasła do ViewModelu.</summary>
public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _settings;
    private bool _canClose;
    private bool _isClearing;

    public SettingsWindow(SettingsViewModel settings)
    {
        InitializeComponent();
        this.FitToScreen();
        DataContext = _settings = settings;
        settings.CloseRequested += () =>
        {
            _canClose = true;
            Close();
        };
        settings.PropertyChanged += OnSettingsChanged;
        Loaded += (_, _) =>
        {
            _ = _settings.Backup.RefreshAsync();
            NameBox.Focus();

            // Dopiero gdy to okno już widać, bo następne otwiera się na nim.
            Dispatcher.BeginInvoke(_settings.Open, DispatcherPriority.Background);
        };
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        e.Cancel = !_canClose && !_settings.CanClose();
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsViewModel.Selected))
        {
            ProgramScroll.ScrollToTop();
        }
    }

    private void OnTokenChanged(object sender, RoutedEventArgs e)
    {
        if (!_isClearing && sender is PasswordBox { DataContext: TokenEditor token } box)
        {
            token.Enter(box.Password);
        }
    }

    /// <summary>Pole przechodzi do innego programu: wpisany tekst nie może trafić do jego tokenu.</summary>
    private void OnTokenOwnerChanged(object sender, DependencyPropertyChangedEventArgs e) => Clear((PasswordBox)sender);

    /// <summary>„Usuń token” usuwa też to, co jest wpisane w polu obok.</summary>
    private void OnTokenRemoved(object sender, RoutedEventArgs e)
    {
        var box = ((Panel)VisualTreeHelper.GetParent((Button)sender)).Children.OfType<PasswordBox>().Single();
        Clear(box);
        box.Focus(); // Przycisk zaraz się wyłączy.
    }

    private void Clear(PasswordBox box)
    {
        _isClearing = true;
        box.Clear();
        _isClearing = false;
    }
}
