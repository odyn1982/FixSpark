using System.Diagnostics;
using System.Globalization;

namespace FixSpark.Core;

/// <summary>Dane, które program dopisuje do zgłoszenia sam.</summary>
internal static class SystemInfo
{
    public static string Windows { get; } = Name(Environment.OSVersion);

    public static string Name(OperatingSystem system)
    {
        var build = system.Version.Build.ToString(CultureInfo.InvariantCulture);
        return system.Platform != PlatformID.Win32NT ? system.VersionString
            : system.Version.Major < 10 ? $"Windows {system.Version.ToString(3)}"
            : system.Version.Build >= 22000 ? $"Windows 11 (kompilacja {build})"
            : $"Windows 10 (kompilacja {build})";
    }

    /// <summary>Wersja programu z jego pliku EXE; null, gdy nie da się jej odczytać.</summary>
    public static string? FileVersion(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            var info = FileVersionInfo.GetVersionInfo(path.Trim());
            var version = string.IsNullOrWhiteSpace(info.ProductVersion) ? info.FileVersion : info.ProductVersion;

            // Po „+” programy .NET mają numer zapisu kodu.
            return version?.Split('+')[0].Trim() is { Length: > 0 } text ? text : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
