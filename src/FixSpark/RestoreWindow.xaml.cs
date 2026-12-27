using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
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
        if (CopiesBox.IsKeyboardFocused && _restore.Selected is { } newest)
        {
            // Kursor na samej liście nie reaguje na pierwsze naciśnięcie strzałki.
            CopiesBox.UpdateLayout();
            (CopiesBox.ItemContainerGenerator.ContainerFromItem(newest) as ListBoxItem)?.Focus();
        }
    }

    /// <summary>W czasie przywracania okno czeka na koniec.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        e.Cancel = _restore.IsRestoring;
    }
}
