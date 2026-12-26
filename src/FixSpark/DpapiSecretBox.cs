using System.Security.Cryptography;
using System.Text;
using FixSpark.Core;

namespace FixSpark;

/// <summary>Szyfrowanie Windows (DPAPI): tekst odczyta tylko to samo konto na tym samym komputerze.</summary>
public sealed class DpapiSecretBox : ISecretBox
{
    private static readonly byte[] Purpose = Encoding.UTF8.GetBytes("FixSpark token");

    public string Protect(string text) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(text), Purpose, DataProtectionScope.CurrentUser));

    public string? Unprotect(string text)
    {
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(text), Purpose, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null;
        }
    }
}
