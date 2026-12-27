using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using FixSpark.Core;

namespace FixSpark;

/// <summary>Karta nad zegarem. Nie zabiera kursora innemu programowi i nie ma jej w Alt+Tab ani na pasku zadań.</summary>
public partial class NotificationWindow : Window
{
    private const int NoActivate = 0x08000000;
    private const int ToolWindow = 0x80;

    private static readonly TimeSpan Fade = TimeSpan.FromMilliseconds(180);

    private readonly NotificationsViewModel _notifications;

    private NotificationWindow(NotificationsViewModel notifications)
    {
        InitializeComponent();
        DataContext = _notifications = notifications;
        SizeChanged += (_, _) => Place();
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(Place);
        if (SystemParameters.ClientAreaAnimation)
        {
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Fade));
        }
    }

    /// <summary>Pokazuje kartę zawsze, gdy ma być widoczna.</summary>
    public static void Follow(NotificationsViewModel notifications)
    {
        NotificationWindow? window = null;
        notifications.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(NotificationsViewModel.IsVisible))
            {
                return;
            }

            if (notifications.IsVisible)
            {
                window = new NotificationWindow(notifications);
                window.Show();
            }
            else
            {
                window?.Leave();
                window = null;
            }
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var source = (HwndSource)PresentationSource.FromVisual(this);
        SetWindowLong(source.Handle, -20, GetWindowLong(source.Handle, -20) | NoActivate | ToolWindow);
        source.AddHook(OnMessage);
        Place();
    }

    private void OnMouseEnter(object sender, MouseEventArgs e) => _notifications.Hold(true);

    private void OnMouseLeave(object sender, MouseEventArgs e) => _notifications.Hold(false);

    private void Leave()
    {
        IsHitTestVisible = false; // Znikająca karta nie przyjmuje już kliknięć.
        _notifications.Hold(false);
        if (!SystemParameters.ClientAreaAnimation)
        {
            Close();
            return;
        }

        var leaving = new DoubleAnimation(0, Fade);
        leaving.Completed += (_, _) => Close();
        BeginAnimation(OpacityProperty, leaving);
    }

    /// <summary>Prawy dolny róg miejsca bez paska zadań na głównym monitorze. Wprost w pikselach, bo monitory mogą mieć różne powiększenie.</summary>
    private void Place()
    {
        var area = default(Rect32);
        if (PresentationSource.FromVisual(this) is HwndSource source && SystemParametersInfo(0x30, 0, ref area, 0)) // SPI_GETWORKAREA
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var (width, height) = ((int)Math.Ceiling(ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(ActualHeight * dpi.DpiScaleY));
            SetWindowPos(source.Handle, 0, Math.Max(area.Left, area.Right - width), Math.Max(area.Top, area.Bottom - height), 0, 0, 0x1 | 0x4 | 0x10); // Bez zmiany rozmiaru, kolejności i kursora.
        }
    }

    private nint OnMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        switch (message)
        {
            case 0x21: // WM_MOUSEACTIVATE: kliknięcie działa, ale kursor zostaje tam, gdzie był.
                handled = true;
                return 3;
            case 0x7E or 0x1A: // Inna rozdzielczość albo przesunięty pasek zadań.
                Dispatcher.BeginInvoke(Place);
                break;
        }

        return 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect32
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(nint window, int index, int value);

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint size, ref Rect32 area, uint change);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
