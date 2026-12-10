using System.Runtime.InteropServices;

namespace LokalDesk.Net;

internal enum FirewallState
{
    /// <summary>Für diese .exe gibt es noch keine Regel: Windows wird gleich fragen.</summary>
    NoRule,

    /// <summary>Eingehende Verbindungen sind erlaubt.</summary>
    Allowed,

    /// <summary>Es gibt nur eine Blockier-Regel (die Abfrage wurde früher abgebrochen).</summary>
    Blocked,

    /// <summary>Liess sich nicht feststellen.</summary>
    Unknown,
}

/// <summary>
/// Schaut nur nach, ob die Windows-Firewall diese .exe schon kennt. Es wird nichts verändert.
/// Daraus ergibt sich, ob vor dem Start der Hinweis auf die Firewall-Abfrage nötig ist.
/// </summary>
internal static class FirewallCheck
{
    private const int DirectionInbound = 1;
    private const int ActionAllow = 1;

    public static FirewallState Inspect()
    {
        var exePath = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exePath))
        {
            return FirewallState.Unknown;
        }

        object? policyObject = null;
        try
        {
            var type = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            if (type is null)
            {
                return FirewallState.Unknown;
            }

            policyObject = Activator.CreateInstance(type);
            dynamic policy = policyObject!;
            var allowed = false;
            var blocked = false;
            foreach (dynamic rule in policy.Rules)
            {
                try
                {
                    string? application = rule.ApplicationName;
                    if (application is null ||
                        !string.Equals(Environment.ExpandEnvironmentVariables(application), exePath,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (!(bool)rule.Enabled || (int)rule.Direction != DirectionInbound)
                    {
                        continue;
                    }

                    if ((int)rule.Action == ActionAllow)
                    {
                        allowed = true;
                    }
                    else
                    {
                        blocked = true;
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(rule);
                }
            }

            // Blockier-Regeln haben in der Windows-Firewall Vorrang vor Erlauben-Regeln.
            return blocked ? FirewallState.Blocked : allowed ? FirewallState.Allowed : FirewallState.NoRule;
        }
        catch (Exception)
        {
            return FirewallState.Unknown;
        }
        finally
        {
            if (policyObject is not null && Marshal.IsComObject(policyObject))
            {
                Marshal.ReleaseComObject(policyObject);
            }
        }
    }
}
