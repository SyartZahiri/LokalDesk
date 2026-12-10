using System.Text.RegularExpressions;

namespace LokalDesk.Core.Transport;

/// <summary>
/// Hilfen für die Internet-Freigabe über einen Cloudflare-Tunnel ohne Konto («Quick Tunnel»).
/// cloudflared meldet die öffentliche Adresse in seiner Ausgabe, hier wird sie herausgelesen.
/// </summary>
public static partial class QuickTunnel
{
    /// <summary>Unter dieser Domain vergibt Cloudflare die Adressen für Tunnel ohne Konto.</summary>
    public const string Domain = "trycloudflare.com";

    /// <summary>
    /// Sucht in einer Ausgabezeile von cloudflared die öffentliche Adresse und gibt den Hostnamen
    /// zurück, zum Beispiel <c>stille-wolke-1234.trycloudflare.com</c>. Sonst null.
    /// </summary>
    public static string? FindHost(string? line)
    {
        if (string.IsNullOrEmpty(line))
        {
            return null;
        }

        var match = UrlPattern().Match(line);
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>Nur ein einzelner Name direkt unter trycloudflare.com gilt, nichts anderes.</summary>
    public static bool IsValidHost(string? host) => host is not null && HostPattern().IsMatch(host);

    [GeneratedRegex(@"https://([a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.trycloudflare\.com)(?![a-z0-9.-])", RegexOptions.CultureInvariant)]
    private static partial Regex UrlPattern();

    [GeneratedRegex(@"^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.trycloudflare\.com\z", RegexOptions.CultureInvariant)]
    private static partial Regex HostPattern();
}
