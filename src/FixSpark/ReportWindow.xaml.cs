using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using FixSpark.Core;

namespace FixSpark;

/// <summary>Okno zgłoszenia. Tu jest tylko to, co dotyczy klawiatury, przeciągania i zamykania.</summary>
public partial class ReportWindow : Window
{
    private readonly ReportViewModel _report;
    private bool _isClosing;
    private bool _canClose;
    private IInputElement? _focused;

    public ReportWindow(ReportViewModel report)
    {
        InitializeComponent();
        this.FitToScreen();
        DataContext = _report = report;
        report.CloseRequested += Close;
        report.PropertyChanged += OnReportChanged;
        Application.Current.SessionEnding += OnSessionEnding;
        Loaded += OnLoaded;
        Closed += OnClosed;
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_canClose)
        {
            return;
        }

        // Najpierw szkic, potem zamknięcie.
        e.Cancel = true;
        if (_isClosing)
        {
            return;
        }

        _isClosing = true;
        _canClose = await _report.CloseAsync();
        _isClosing = false;
        if (_canClose)
        {
            // Nie z wnętrza tego samego zamykania, bo WPF na to nie pozwala.
            _ = Dispatcher.BeginInvoke(Close);
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        await _report.StartAsync();
        TitleBox.Focus();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        Application.Current.SessionEnding -= OnSessionEnding;
        _report.CloseRequested -= Close;
        _report.PropertyChanged -= OnReportChanged;
        _report.Dispose();
    }

    /// <summary>Windows się zamyka i nie będzie czekać; szkic jest na dysku najdalej sekundę po ostatnim znaku.</summary>
    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e) => _canClose = true;

    private void OnReportChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Pola wyłączone na czas zapisu tracą kursor; bez tego klawiatura zostałaby nigdzie.
        if (e.PropertyName == nameof(ReportViewModel.IsBusy) && _report.IsBusy)
        {
            _focused = Keyboard.FocusedElement;
        }
        else if (e.PropertyName == nameof(ReportViewModel.IsReady) && _report.IsReady)
        {
            var target = _report.HasContent && _focused is UIElement { IsVisible: true } element ? element : TitleBox;
            Dispatcher.BeginInvoke(() => target.Focus(), DispatcherPriority.Input);
        }
    }

    private void OnScrollSizeChanged(object sender, SizeChangedEventArgs e) =>
        DescriptionBox.MaxHeight = Math.Max(DescriptionBox.MinHeight, Scroll.ViewportHeight * 0.7);

    /// <summary>Ctrl+V w polu tekstowym wkleja tekst, a gdy tekstu nie ma, obraz albo pliki.</summary>
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var isPaste = (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control)
            || (e.Key == Key.Insert && Keyboard.Modifiers == ModifierKeys.Shift);
        if (!isPaste || _report.IsBusy)
        {
            return;
        }

        try
        {
            if (Keyboard.FocusedElement is TextBoxBase && WpfClipboardFiles.HasText())
            {
                return;
            }
        }
        catch (ExternalException)
        {
            // Zajęty schowek: polecenie niżej spróbuje jeszcze raz i powie o tym w oknie.
        }

        e.Handled = true;
        _report.PasteCommand.Execute(null);
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = _report.IsBusy ? DragDropEffects.None : DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private async void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            e.Handled = true;
            if (!_report.IsBusy)
            {
                await _report.AddFilesAsync(paths);
            }
        }
    }
}
