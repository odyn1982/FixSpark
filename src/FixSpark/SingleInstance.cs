using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using FixSpark.Core;
using Microsoft.Win32;

namespace FixSpark;

/// <summary>Jeden FixSpark na folder z ustawieniami. Kolejne uruchomienie oddaje mu swoje dane i się kończy.</summary>
internal static class SingleInstance
{
    // Dłużej niż okno ma na potwierdzenie, zobacz StartChannel.
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Inne konto, inna sesja Windows i inny folder danych mają własną nazwę, więc dwie kopie programu nie odbierają danych zamiast siebie.
    /// Do potoku i tak wpuszcza tylko to konto.
    /// </summary>
    public static string ChannelName(string folder)
    {
        using var user = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{user.User?.Value ?? user.Name}|{process.SessionId}|{FolderLock.Owner(folder) ?? Path.GetFullPath(folder).ToUpperInvariant()}"));
        return "FixSpark-" + Convert.ToHexString(hash)[..16];
    }

    /// <summary>Zajmuje folder albo oddaje argumenty programowi, który go używa.</summary>
    /// <param name="folderLock">Null, gdy ten program ma się zakończyć albo nikt nie odpowiedział.</param>
    /// <returns>Fałsz, gdy folder jest zajęty, a program, który go używa, nie odpowiada.</returns>
    /// <exception cref="IOException">Folder jest niedostępny.</exception>
    /// <exception cref="UnauthorizedAccessException">Do folderu nie da się pisać.</exception>
    public static bool TryStart(string folder, StartArguments arguments, out IDisposable? folderLock)
    {
        for (var clock = Stopwatch.StartNew(); ;)
        {
            folderLock = FolderLock.TryTake(folder);
            if (folderLock is not null)
            {
                return true;
            }

            // Poprzedni może się właśnie zamykać albo dopiero uruchamiać, więc obie próby się powtarzają.
            var left = Limit - clock.Elapsed;
            if (left <= TimeSpan.Zero)
            {
                return false;
            }

            var connect = TimeSpan.FromMilliseconds(Math.Min(300, left.TotalMilliseconds));
            if (Task.Run(() => StartChannel.SendAsync(ChannelName(folder), arguments, Limit, connect, LetToFront)).GetAwaiter().GetResult())
            {
                return true;
            }

            Thread.Sleep(100);
        }
    }

    /// <summary>Pokazuje otwarte okno na wierzchu, także zminimalizowane.</summary>
    public static void BringToFront(Window window)
    {
        if (window.WindowState == WindowState.Minimized)
        {
            ShowWindow(new WindowInteropHelper(window).Handle, 9); // SW_RESTORE działa także pod otwartym pytaniem, a zmaksymalizowane wraca zmaksymalizowane.
        }

        window.Activate();

        // Samo Activate czasem zostawia okno pod spodem.
        window.Topmost = true;
        window.Topmost = false;
    }

    /// <summary>Zapisuje w Windows, gdzie leży program, żeby inne programy mogły go znaleźć.</summary>
    /// <param name="hasData">Bez danych nie zastępuje kopii, która je ma: przy następnym starcie nie dałoby się ich znaleźć.</param>
    public static void RememberPlace(bool hasData)
    {
        try
        {
            if (StartArguments.IsPublished(Environment.ProcessPath, Path.GetTempPath())
                && (hasData || DataFolder.FindOther(Path.GetDirectoryName(Environment.ProcessPath)!, RememberedPlace()) is null))
            {
                using var key = Registry.CurrentUser.CreateSubKey(@"Software\FixSpark");
                key.SetValue("Sciezka", Environment.ProcessPath!);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            // Inny program zapyta wtedy o plik. FixSparkowi to nie przeszkadza.
        }
    }

    /// <summary>Plik programu, który ostatnio zapisał swoje miejsce.</summary>
    public static string? RememberedPlace()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\FixSpark");
            return key?.GetValue("Sciezka") as string;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            return null;
        }
    }

    /// <summary>Windows pozwala wyjść na wierzch tylko temu, komu pozwoli program uruchomiony przez osobę, czyli ten.</summary>
    private static void LetToFront(NamedPipeClientStream pipe)
    {
        if (GetNamedPipeServerProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out var id))
        {
            AllowSetForegroundWindow(id);
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint window, int command);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(nint pipe, out uint processId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
