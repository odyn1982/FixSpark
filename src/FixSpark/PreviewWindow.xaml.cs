using System.Windows;

namespace FixSpark;

/// <summary>„Pokaż, co wyślę”: wszystko, co opuści komputer. Tylko do czytania i kopiowania.</summary>
public partial class PreviewWindow : Window
{
    public PreviewWindow()
    {
        InitializeComponent();
        this.FitToScreen();
        Loaded += (_, _) => CloseButton.Focus();
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
