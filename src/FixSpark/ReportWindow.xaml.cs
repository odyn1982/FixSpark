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
    private bool _hadContent;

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

    /// <summary>Trwa zamykanie; po nim okno jest zamknięte albo osoba wybrała, że ma zostać.</summary>
    public bool IsClosing => _isClosing || _canClose;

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
        try
        {
            _canClose = await _report.CloseAsync();
        }
        finally
        {
            _isClosing = false;
        }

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
    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        if (!_report.CanEndSession)
        {
            e.Cancel = true;
            _ = _report.FlushDraftAsync();
            return;
        }
        _canClose = true;
        Dispatcher.BeginInvoke(() => _canClose = false, DispatcherPriority.ContextIdle);
    }

    private void OnReportChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Pola wyłączone na czas zapisu tracą kursor; bez tego klawiatura zostałaby nigdzie.
        if (e.PropertyName == nameof(ReportViewModel.IsBusy) && _report.IsBusy)
        {
            (_focused, _hadContent) = (Keyboard.FocusedElement, _report.HasContent);
        }
        else if (e.PropertyName == nameof(ReportViewModel.IsReady) && _report.IsReady)
        {
            // Po wysłaniu okno jest puste i czeka na następny tytuł.
            var isEmptied = _hadContent && !_report.HasContent;
            var target = !isEmptied && _focused is UIElement { IsVisible: true } element ? element : TitleBox;
            Dispatcher.BeginInvoke(() => Return(target, toTop: isEmptied), DispatcherPriority.Input);
        }
    }

    /// <param name="toTop">Kursor w tytule przewinąłby okno tylko do niego, a wynik wysłania jest wyżej.</param>
    private void Return(UIElement target, bool toTop)
    {
        target.Focus();
        if (toTop)
        {
            UpdateLayout();
            Scroll.ScrollToTop();
            SentScroll.ScrollToTop();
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
