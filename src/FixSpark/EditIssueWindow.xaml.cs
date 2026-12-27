using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using FixSpark.Core;

namespace FixSpark;

/// <summary>Okno „Edytuj zgłoszenie”.</summary>
public partial class EditIssueWindow : Window
{
    private readonly EditIssueViewModel _edit;
    private IInputElement? _lastField;

    public EditIssueWindow(EditIssueViewModel edit)
    {
        InitializeComponent();
        this.FitToScreen();
        DataContext = _edit = edit;
        edit.CloseRequested += Close;
        Loaded += (_, _) => TitleBox.Focus();

        // W czasie zapisu pola są wyłączone i tracą kursor, a po pytaniu albo błędzie osoba pisze dalej.
        AddHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, e) => _lastField = e.NewFocus is TextBoxBase or ComboBox ? e.NewFocus : _lastField), handledEventsToo: true);
        edit.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(EditIssueViewModel.IsReady) && edit.IsReady)
            {
                Dispatcher.BeginInvoke(() => (_lastField ?? TitleBox).Focus(), DispatcherPriority.Input);
            }
        };
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        e.Cancel = !_edit.CanClose();
    }
}
