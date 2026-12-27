using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using FixSpark.Core;

namespace FixSpark;

/// <summary>Ikona przy zegarze, wprost przez Shell_NotifyIcon. O nowym uruchomieniu paska zadań mówi <see cref="TaskbarCreated"/>.</summary>
internal sealed class TrayIcon : ITrayIcon, IDisposable
{
    private const uint Id = 1;
    private const int Callback = 0x8001; // WM_APP + 1

    // Zwykłe schowane okno, a nie HWND_MESSAGE, bo do tamtego Windows nie wysyła „TaskbarCreated”.
    private readonly HwndSource _window = new(new HwndSourceParameters("FixSpark – ikona") { Width = 0, Height = 0, WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x80 });
    private readonly uint _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private readonly ContextMenu _menu;
    private nint _icon;
    private bool _isWanted;
    private bool _isShown;

    /// <param name="menu">Pod prawym przyciskiem.</param>
    public TrayIcon(ContextMenu menu)
    {
        _menu = menu;
        _window.AddHook(OnMessage);
        ChangeWindowMessageFilterEx(_window.Handle, _taskbarCreated, 1, 0); // Bez tego program uruchomiony jako administrator nie dostaje tej wiadomości.
    }

    /// <summary>Kliknięcie ikony albo Enter na niej.</summary>
    public event Action? Clicked;

    /// <summary>Pasek zadań uruchomił się od nowa i nie ma na nim ikony.</summary>
    public event Action? TaskbarCreated;

    public bool Show()
    {
        _isWanted = true;
        return _isShown = _isShown || Add();
    }

    public bool Renew()
    {
        if (!_isWanted)
        {
            return true;
        }

        Remove(); // Po samej zmianie powiększenia stara ikona jeszcze jest.
        return _isShown = Add();
    }

    public void Hide()
    {
        _isWanted = false;
        if (_isShown)
        {
            _isShown = false;
            Remove();
        }
    }

    public void Dispose()
    {
        Hide();
        _menu.IsOpen = false;
        _window.Dispose();
        if (_icon != 0)
        {
            DestroyIcon(_icon);
            _icon = 0;
        }
    }

    private bool Add()
    {
        if (_icon == 0)
        {
            ExtractIconEx(Environment.ProcessPath ?? "", 0, 0, out _icon, 1);
        }

        var data = Data();
        (data.Flags, data.CallbackMessage, data.Icon, data.Tip) = (0x1 | 0x2 | 0x4 | 0x80, Callback, _icon, "FixSpark"); // Komunikat, ikona, dymek.

        // Obciążony pasek zadań potrafi odmówić, choć ikonę dodał; wtedy da się ją zmienić.
        if (!Shell_NotifyIcon(0, ref data) && !Shell_NotifyIcon(1, ref data))
        {
            return false;
        }

        data.Version = 4;
        Shell_NotifyIcon(4, ref data);
        return true;
    }

    private void Remove()
    {
        var data = Data();
        Shell_NotifyIcon(2, ref data);
    }

    private NotifyIconData Data() => new() { Size = Marshal.SizeOf<NotifyIconData>(), Window = _window.Handle, Id = Id, Tip = "", Info = "", InfoTitle = "" };

    private nint OnMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == _taskbarCreated)
        {
            TaskbarCreated?.Invoke();
        }
        else if (message == Callback)
        {
            handled = true;
            switch ((int)lParam & 0xFFFF)
            {
                case 0x400 or 0x401: // NIN_SELECT, NIN_KEYSELECT
                    Clicked?.Invoke();
                    break;
                case 0x7B: // WM_CONTEXTMENU
                    SetForegroundWindow(_window.Handle); // Bez tego kliknięcie obok nie zamyka menu.
                    _menu.Placement = PlacementMode.MousePoint;
                    _menu.IsOpen = true;
                    break;
            }
        }

        return 0;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int Size;
        public nint Window;
        public uint Id;
        public uint Flags;
        public uint CallbackMessage;
        public nint Icon;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Tip;
        public uint State;
        public uint StateMask;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string Info;
        public uint Version;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string InfoTitle;
        public uint InfoFlags;
        public Guid Item;
        public nint BalloonIcon;
    }

    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIcon(int message, ref NotifyIconData data);

    [DllImport("shell32.dll", EntryPoint = "ExtractIconExW", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string file, int index, nint large, out nint small, uint count);

    [DllImport("user32.dll", EntryPoint = "RegisterWindowMessageW", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ChangeWindowMessageFilterEx(nint window, uint message, uint action, nint result);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint icon);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);
}
