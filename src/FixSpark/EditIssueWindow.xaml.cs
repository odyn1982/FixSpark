using System.ComponentModel;
using System.Windows;
using FixSpark.Core;

namespace FixSpark;

/// <summary>Okno „Edytuj zgłoszenie”.</summary>
public partial class EditIssueWindow : Window
{
    private readonly EditIssueViewModel _edit;

    public EditIssueWindow(EditIssueViewModel edit)
    {
        InitializeComponent();
        this.FitToScreen();
        DataContext = _edit = edit;
        edit.CloseRequested += Close;
        Loaded += (_, _) => TitleBox.Focus();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        e.Cancel = !_edit.CanClose();
    }
}
