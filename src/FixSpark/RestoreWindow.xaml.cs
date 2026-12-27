using System.ComponentModel;
using System.Windows;
using FixSpark.Core;

namespace FixSpark;

/// <summary>Okno „Przywróć z kopii”.</summary>
public partial class RestoreWindow : Window
{
    private readonly RestoreViewModel _restore;

    public RestoreWindow(RestoreViewModel restore)
    {
        InitializeComponent();
        this.FitToScreen();
        DataContext = _restore = restore;
        restore.CloseRequested += Close;
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        CopiesBox.Focus();
        await _restore.StartAsync();
    }

    /// <summary>W czasie przywracania okno czeka na koniec.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        e.Cancel = _restore.IsRestoring;
    }
}
