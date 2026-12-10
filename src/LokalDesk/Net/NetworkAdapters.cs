using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace LokalDesk.Net;

/// <summary>Ein Netzwerkadapter mit einer IPv4-Adresse, die im Link stehen kann.</summary>
internal sealed record AdapterChoice(string Name, IPAddress Address, bool HasGateway)
{
    public string Display => $"{Name}  –  {Address}";
}

internal static class NetworkAdapters
{
    /// <summary>
    /// Alle aktiven Adapter mit IPv4-Adresse. Zuoberst stehen die mit Standardgateway,
    /// also normalerweise das WLAN oder LAN, in dem auch die andere Person ist.
    /// </summary>
    public static List<AdapterChoice> List()
    {
        var result = new List<AdapterChoice>();
        NetworkInterface[] interfaces;
        try
        {
            interfaces = NetworkInterface.GetAllNetworkInterfaces();
        }
        catch (NetworkInformationException)
        {
            return result;
        }

        foreach (var adapter in interfaces)
        {
            if (adapter.OperationalStatus != OperationalStatus.Up ||
                adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
            {
                continue;
            }

            IPInterfaceProperties properties;
            try
            {
                properties = adapter.GetIPProperties();
            }
            catch (NetworkInformationException)
            {
                continue;
            }

            var hasGateway = properties.GatewayAddresses.Any(g =>
                g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));

            foreach (var unicast in properties.UnicastAddresses)
            {
                var address = unicast.Address;
                if (address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address))
                {
                    result.Add(new AdapterChoice(adapter.Name, address, hasGateway));
                }
            }
        }

        return result
            .OrderByDescending(a => a.HasGateway)
            .ThenBy(a => IsAutoConfigured(a.Address))
            .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>169.254.x.x: Windows hat sich die Adresse selbst gegeben, weil kein DHCP antwortet.</summary>
    private static bool IsAutoConfigured(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        return bytes[0] == 169 && bytes[1] == 254;
    }
}
