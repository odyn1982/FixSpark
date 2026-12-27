using System.ComponentModel;
using System.Windows;

namespace FixSpark;

/// <summary>Widać je od zamknięcia poprzedniej wersji do pokazania się nowej. Osoba go nie zamyka, bo podmiana i tak trwa dalej.</summary>
public partial class UpdatingWindow : Window
{
    private bool _isDone;

    public UpdatingWindow() => InitializeComponent();

    public void Finish()
    {
        _isDone = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        e.Cancel = !_isDone;
    }
}
