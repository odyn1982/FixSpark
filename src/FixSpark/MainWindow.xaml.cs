using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using FixSpark.Core;

namespace FixSpark;

/// <summary>Okno główne z listą zgłoszeń. Tu jest tylko to, co dotyczy klawiatury, zaznaczania i zamykania.</summary>
public partial class MainWindow : Window, ITrayWindow
{
    private readonly IssueListViewModel _list;
    private readonly Tray _tray;
    private readonly CancellationTokenSource _stop = new();
    private bool _isClosing;
    private bool _canClose;
    private bool _hadFocus;

    public MainWindow(IssueListViewModel list, Tray tray)
    {
        _tray = tray;
        InitializeComponent();
        this.FitToScreen();
        DataContext = _list = list;
        (ListRow.Height, DetailsRow.Height) = (new(1 - list.DetailsShare, GridUnitType.Star), new(list.DetailsShare, GridUnitType.Star));
        list.PropertyChanging += OnListChanging;
        list.PropertyChanged += OnListChanged;
        Application.Current.SessionEnding += OnSessionEnding;
        Loaded += OnLoaded;
        Closed += OnClosed;
        // Przycisk, który otworzył inne okno, był w tym czasie wyłączony, więc kursor nie ma do czego wrócić, a skróty by nie działały.
        Activated += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (IsActive && Keyboard.FocusedElement is null or MainWindow)
            {
                FocusSelected();
            }
        }, DispatcherPriority.Background);
        StateChanged += (_, _) =>
        {
            if (WindowState == WindowState.Minimized)
            {
                _tray.OnMinimized();
            }
        };
    }

    public bool IsHidden => !IsVisible;

    /// <summary>Trwa zamykanie; po nim okno jest zamknięte albo osoba wybrała, że ma zostać.</summary>
    public bool IsClosing => _isClosing || _canClose;

    public bool AsksBeforeClosing => _list.AsksBeforeClosing;

    public void Minimize() => WindowState = WindowState.Minimized;

    public void Restore()
    {
        Show();
        SingleInstance.BringToFront(this);
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_canClose)
        {
            return;
        }

        // Najpierw pytanie o niewysłaną odpowiedź i zapis filtrów, potem zamknięcie.
        e.Cancel = true;
        if (_isClosing || _tray.HoldsClosing())
        {
            return;
        }

        _isClosing = true;
        try
        {
            _canClose = await _list.CloseAsync();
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
        IssueList.Focus();
        await _list.StartAsync();
        await _list.KeepRefreshingAsync(_stop.Token);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _stop.Cancel();
        Application.Current.SessionEnding -= OnSessionEnding;
        _list.PropertyChanging -= OnListChanging;
        _list.PropertyChanged -= OnListChanged;
    }

    /// <summary>Windows się zamyka i nie będzie czekać. Niewysłana odpowiedź nie ma szkicu, więc wtedy prosi o wstrzymanie.</summary>
    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        if (_list.HoldsWindows())
        {
            e.Cancel = true;
            _tray.Restore(); // Powód jest w tym oknie.
            return;
        }

        // Zamykanie może jeszcze odwołać coś innego. Prawdziwe zamknie okno, zanim przyjdzie kolej na to polecenie.
        _canClose = true;
        Dispatcher.BeginInvoke(() => _canClose = false, DispatcherPriority.ContextIdle);
    }

    private void OnListChanging(object? sender, PropertyChangingEventArgs e)
    {
        if (e.PropertyName == nameof(IssueListViewModel.Rows))
        {
            _hadFocus = IssueList.IsKeyboardFocusWithin;
        }
    }

    private void OnListChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IssueListViewModel.Details))
        {
            DetailsScroll.ScrollToTop();
        }

        if (e.PropertyName != nameof(IssueListViewModel.SelectedRows)
            || IssueList.SelectedItems.Cast<IssueRow>().ToHashSet().SetEquals(_list.SelectedRows))
        {
            return;
        }

        // Nowe wiersze zdjęły zaznaczenie i kursor.
        IssueList.SelectRows(_list.SelectedRows);
        if (_hadFocus)
        {
            _hadFocus = false;
            Dispatcher.BeginInvoke(FocusSelected, DispatcherPriority.Input);
        }
    }

    /// <summary>Przewija listę do zaznaczonego zgłoszenia, które zmieni się zaraz po tym wywołaniu.</summary>
    public void FocusList() => Dispatcher.BeginInvoke(FocusSelected, DispatcherPriority.Input);

    private void FocusSelected()
    {
        if (IssueList.SelectedItem is { } row)
        {
            IssueList.ScrollIntoView(row);
            IssueList.UpdateLayout();
            if (IssueList.ItemContainerGenerator.ContainerFromItem(row) is ListViewItem line)
            {
                line.Focus();
                return;
            }
        }

        IssueList.Focus();
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => _list.Select([.. IssueList.SelectedItems.Cast<IssueRow>()]);

    private void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && _list.OpenCommand.CanExecute(null))
        {
            _list.OpenCommand.Execute(null);
        }
    }

    /// <summary>W niskim oknie komunikaty przewijają się w małym polu, żeby zostało miejsce na listę i szczegóły.</summary>
    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        NoticesScroll.MaxHeight = Math.Clamp((ActualHeight * 0.3) - 100, 40, 200);

        // Przy pisaniu odpowiedzi w bardzo niskim oknie lista i szczegóły ustępują jej miejsca.
        var isLow = ActualHeight < 600;
        (ListRow.MinHeight, DetailsRow.MinHeight) = isLow ? (0, 0) : (80, 60);
    }

    private void OnSplitterMoved(object sender, DragCompletedEventArgs e) => KeepDetailsShare();

    private void OnSplitterKeyUp(object sender, KeyEventArgs e) => KeepDetailsShare();

    /// <summary>Zapamiętana jest część, a nie punkty, bo okno ma na innym monitorze inną wysokość.</summary>
    private void KeepDetailsShare()
    {
        var (list, details) = (ListRow.Height.Value, DetailsRow.Height.Value);
        if (list + details > 0)
        {
            _list.DetailsShare = Math.Clamp(details / (list + details), 0.1, 0.9);
        }
    }

    /// <summary>Tytuł zajmuje miejsce, które zostaje po pozostałych kolumnach, a gdy go brakuje, zwężają się też one.</summary>
    private void OnListSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged)
        {
            var fixedWidth = ((GridView)IssueList.View).Columns.Except([ProgramColumn, ModelColumn, AuthorColumn, TitleColumn]).Sum(column => column.Width);
            (ProgramColumn.Width, ModelColumn.Width, AuthorColumn.Width, TitleColumn.Width) =
                ColumnWidths.Fit(IssueList.ActualWidth - fixedWidth - SystemParameters.VerticalScrollBarWidth - 14);
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            SearchBox.Focus();
            SearchBox.SelectAll();
        }
    }

    /// <summary>Polecenie otwiera pole odpowiedzi zaraz po tym zdarzeniu, więc kursor idzie tam chwilę później.</summary>
    private void OnReply(object sender, RoutedEventArgs e) => Dispatcher.BeginInvoke(
        () => ReplyBox.Focus(), DispatcherPriority.Input);

    /// <summary>Ctrl+V wkleja tekst, a gdy tekstu nie ma, obraz albo pliki.</summary>
    private void OnReplyKeyDown(object sender, KeyEventArgs e)
    {
        var isPaste = (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control)
            || (e.Key == Key.Insert && Keyboard.Modifiers == ModifierKeys.Shift);
        if (!isPaste)
        {
            return;
        }

        try
        {
            if (WpfClipboardFiles.HasText())
            {
                return;
            }
        }
        catch (ExternalException)
        {
            // Zajęty schowek: polecenie niżej spróbuje jeszcze raz i powie o tym w oknie.
        }

        e.Handled = true;
        _list.Details?.PasteCommand.Execute(null);
    }
}
