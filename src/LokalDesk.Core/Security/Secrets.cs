using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace LokalDesk.Core.Security;

/// <summary>Erzeugt Link-Code und PIN aus dem kryptografischen Zufallsgenerator des Systems.</summary>
public static class Secrets
{
    /// <summary>18 Bytes = 144 Bit Zufall im Link (Vorgabe: mindestens 128 Bit).</summary>
    public const int TokenBytes = 18;

    public const int PinLength = 6;

    /// <summary>Zufallscode für den Link, Base64url ohne Füllzeichen (24 Zeichen).</summary>
    public static string NewToken()
    {
        Span<byte> bytes = stackalloc byte[TokenBytes];
        RandomNumberGenerator.Fill(bytes);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>6-stellige PIN, gleichverteilt von 000000 bis 999999.</summary>
    public static string NewPin() =>
        RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", CultureInfo.InvariantCulture);

    /// <summary>
    /// Vergleich in konstanter Zeit. Nur die Länge kann über die Laufzeit erkennbar sein,
    /// und die ist bei Link-Code und PIN ohnehin bekannt.
    /// </summary>
    public static bool FixedTimeEquals(string? a, string? b)
    {
        if (a is null || b is null)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
    }
}
