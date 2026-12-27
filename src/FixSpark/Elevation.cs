using System.Runtime.InteropServices;
using System.Security.Principal;

namespace FixSpark;

/// <summary>Czy program działa z „Uruchom jako administrator”.</summary>
internal static class Elevation
{
    private const int TokenElevationType = 18;
    private const int Full = 2;

    /// <summary>
    /// Prawda tylko wtedy, gdy zwykły start tej samej osoby miałby mniejsze prawa. Przy wyłączonej kontroli konta użytkownika
    /// administrator ma zawsze te same, więc to nie przeszkadza w przenoszeniu danych.
    /// </summary>
    public static bool IsElevated
    {
        get
        {
            using var user = WindowsIdentity.GetCurrent();
            return GetTokenInformation(user.AccessToken.DangerousGetHandle(), TokenElevationType, out var type, sizeof(int), out _) && type == Full;
        }
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(nint token, int kind, out int value, int size, out int needed);
}
