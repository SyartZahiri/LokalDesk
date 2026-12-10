using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LokalDesk.Capture;
using LokalDesk.Core.Sessions;
using LokalDesk.Input;
using LokalDesk.Net;
using LokalDesk.Ui;
using LokalDesk.Server;
using Microsoft.Win32;
using System.Net.Http;

namespace LokalDesk;

public partial class MainWindow : Window
{
    private const string FirewallHint =
        "Gleich fragt die Windows-Firewall, ob LokalDesk im Netzwerk erreichbar sein darf: " +
        "Klicke dort auf «Zulassen», sonst kann die andere Person den Link nicht öffnen.";

    private readonly SessionManager _manager = new();
    private readonly InputInjector _injector = new();
    private readonly SessionOverlay _overlay = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly DispatcherTimer _copiedTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private const string InternetHint =
        "Mit der Internet-Freigabe ist der Link auch ausserhalb deines Netzwerks erreichbar. " +
        "Bild und Eingaben laufen dann verschlüsselt über Server der Firma Cloudflare, die sie technisch einsehen kann. " +
        "Es gelten die Nutzungsbedingungen von Cloudflare für Tunnel ohne Konto.\n\n" +
        "PIN und deine Bestätigung am PC bleiben nötig. Die Freigabe endet, wenn du das Häkchen entfernst oder LokalDesk schliesst.\n\n" +
        "Jetzt über das Internet freigeben?";

    private LanServer? _server;
    private static readonly HttpClient TunnelProbe = new() { Timeout = TimeSpan.FromSeconds(8) };

    private CloudflareTunnel? _tunnel;
    private CancellationTokenSource? _tunnelProbeStop;
    private bool _tunnelReachable; // die Internet-Adresse wurde von aussen wirklich erreicht
    private bool _syncingInternetBox; // das Häkchen wird gerade vom Programm gesetzt, nicht von dir
    private GlobalHotkey? _hotkey;
    private ApprovalDialog? _approval;
    private FirewallState _firewall = FirewallState.Unknown;
    private string? _shownToken;
    private string? _serverError;
    private bool _loadingAdapters;
    private bool _busy;
    private bool _closed;
    private bool _initialized; // erst nach dem Firewall-Hinweis wird der Server gestartet

    public MainWindow()
    {
        InitializeComponent();

        // Die Ereignisse kommen von Netzwerk-Threads und werden auf den Fenster-Thread geholt.
        _manager.Changed += () => OnUi(UpdateUi);
        _manager.Log.Added += entry => OnUi(() => AddLog(entry));
        _manager.ApprovalRequested += request => OnUi(() => ShowApproval(request));
        _manager.RequestClosed += request => OnUi(() => CloseApproval(request));

        // Eingaben werden nur während einer bestätigten Sitzung ausgeführt. Das Ein- und
        // Ausschalten passiert sofort, nicht erst wenn der Fenster-Thread Zeit hat.
        _manager.SessionStarted += session =>
        {
            _injector.Enabled = true;
            OnUi(() => _overlay.Show(session.Name, _hotkey?.DisplayText, () => _manager.EndSession(EndReason.HostEnded)));
        };
        _manager.SessionEnded += (_, _) =>
        {
            _injector.Enabled = false;
            OnUi(_overlay.Hide);
        };

        _timer.Tick += (_, _) =>
        {
            _manager.Tick();
            UpdateCountdown();
        };
        _copiedTimer.Tick += (_, _) =>
        {
            _copiedTimer.Stop();
            CopiedText.Visibility = Visibility.Collapsed;
        };

        SystemEvents.SessionSwitch += OnSessionSwitch;
        SourceInitialized += (_, _) => _hotkey = GlobalHotkey.TryRegister(this, OnHotkey);
        Loaded += async (_, _) => await InitializeAsync();
        Closing += OnClosing;
    }

    /// <summary>Beendet sofort alles, ohne auf den Server zu warten.</summary>
    internal void EmergencyStop()
    {
        _closed = true;
        _tunnel?.Dispose();
        _tunnel = null;
        _manager.Shutdown();
        _injector.Enabled = false;
        _overlay.Hide();
    }

    private async Task InitializeAsync()
    {
        UpdateUi();
        LoadAdapters();

        // Vor dem ersten Lauschen erklären, was die Firewall gleich fragt.
        _firewall = await Task.Run(FirewallCheck.Inspect);
        if (_closed)
        {
            return;
        }

        if (_firewall is FirewallState.NoRule or FirewallState.Unknown)
        {
            MessageBox.Show(this, FirewallHint, "LokalDesk – Hinweis zur Windows-Firewall",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }

        _initialized = true;
        await StartServerAsync();
        _timer.Start();
    }

    private void LoadAdapters()
    {
        _loadingAdapters = true;
        try
        {
            var previous = (AdapterBox.SelectedItem as AdapterChoice)?.Address;
            var adapters = NetworkAdapters.List();
            AdapterBox.ItemsSource = adapters;
            AdapterBox.SelectedItem = adapters.FirstOrDefault(a => a.Address.Equals(previous)) ?? adapters.FirstOrDefault();
        }
        finally
        {
            _loadingAdapters = false;
        }
    }

    /// <summary>Startet den Server auf der gewählten Adresse neu und erzeugt einen frischen Link.</summary>
    private async Task StartServerAsync()
    {
        if (_busy || _closed)
        {
            return;
        }

        _busy = true;
        _serverError = null;
        UpdateUi();
        try
        {
            // Der Tunnel zeigt auf den alten Port: Mit dem Server endet auch die Internet-Freigabe.
            StopTunnel(null);
            _manager.Reset();
            var old = _server;
            _server = null;
            if (old is not null)
            {
                await Task.Run(() => old.DisposeAsync().AsTask());
            }

            if (AdapterBox.SelectedItem is not AdapterChoice choice)
            {
                _serverError = "Es wurde kein aktives Netzwerk mit IPv4-Adresse gefunden. Verbinde den PC mit WLAN oder LAN und klicke auf «Aktualisieren».";
                return;
            }

            if (_closed)
            {
                return;
            }

            _server = await Task.Run(() =>
                LanServer.StartAsync(choice.Address, _manager, () => new GdiScreenSource(), () => new JpegEncoder(), _injector));
            if (_closed)
            {
                var late = _server;
                _server = null;
                await Task.Run(() => late.DisposeAsync().AsTask());
                return;
            }

            _manager.CreateInvitation();
        }
        catch (Exception ex)
        {
            _serverError = "Der Server konnte auf dieser Adresse nicht gestartet werden: " + ex.Message;
        }
        finally
        {
            _busy = false;
            UpdateUi();
        }
    }

    private void UpdateUi()
    {
        if (_closed)
        {
            return;
        }

        var invitation = _manager.Invitation;
        var session = _manager.Session;
        var pending = _manager.Pending;
        var server = _server;
        var open = server is not null && invitation is { State: InvitationState.Open };

        if (open)
        {
            // Läuft die Internet-Freigabe, wird der Link über den Tunnel gezeigt, sonst der im LAN.
            // Der Internet-Link erscheint erst, wenn er nachweislich funktioniert.
            var publicLink = _tunnelReachable ? server!.PublicLinkFor(invitation!.Token) : null;
            var shown = invitation!.Token + "|" + (publicLink is null ? null : server!.PublicHost);
            if (_shownToken != shown)
            {
                var link = publicLink ?? server!.LinkFor(invitation.Token);
                LinkBox.Text = link;
                PinText.Text = invitation.Pin.Insert(3, " ");
                QrImage.Source = QrCodeImage.Create(link);
                _shownToken = shown;
            }

            LinkLabel.Text = publicLink is null
                ? "Link (per Chat oder Mail schicken)"
                : "Internet-Link über Cloudflare (per Chat oder Mail schicken)";

            InvitePanel.Visibility = Visibility.Visible;
            NoInvitePanel.Visibility = Visibility.Collapsed;
            UpdateCountdown();
        }
        else
        {
            // Ein wertloser Link soll nicht mehr sichtbar sein und nicht versehentlich verschickt werden.
            _shownToken = null;
            LinkBox.Text = string.Empty;
            PinText.Text = string.Empty;
            QrImage.Source = null;
            InvitePanel.Visibility = Visibility.Collapsed;
            NoInvitePanel.Visibility = Visibility.Visible;
            (NoInviteTitle.Text, NoInviteText.Text) = DescribeNoInvitation(invitation, session, pending);
        }

        if (session is not null)
        {
            StatusText.Text = $"{session.Name} ({session.RemoteAddress}) steuert diesen PC.";
        }
        else if (pending is not null)
        {
            StatusText.Text = $"{pending.Name} ({pending.RemoteAddress}) möchte zugreifen. Entscheide im Dialog.";
        }
        else if (open)
        {
            StatusText.Text = "Bereit. Es ist niemand verbunden.";
        }
        else
        {
            StatusText.Text = _busy || !_initialized ? "Server wird gestartet …" : "Es ist niemand verbunden.";
        }

        var idle = session is null && pending is null && !_busy && _initialized;
        var tunnelOn = _tunnel is not null;
        SetInternetBox(tunnelOn);
        // Einschalten nur in Ruhe, ausschalten jederzeit.
        InternetBox.IsEnabled = _initialized && !_busy && server is not null && (idle || tunnelOn);
        InternetText.Text = !tunnelOn
            ? "Aus. LokalDesk ist nur in deinem Netzwerk erreichbar."
            : server?.PublicHost is not { } publicHost
                ? "Tunnel wird aufgebaut …"
                : _tunnelReachable
                    ? $"An: erreichbar unter {publicHost}. Bild und Eingaben laufen über Cloudflare."
                    : "Tunnel steht. Die Adresse wird im Internet bekannt gemacht, das dauert oft 1 bis 2 Minuten. Der Link erscheint, sobald er funktioniert …";
        EndButton.Visibility = session is not null ? Visibility.Visible : Visibility.Collapsed;
        NewLinkButton.Visibility = session is null ? Visibility.Visible : Visibility.Collapsed;
        NewLinkButton.IsEnabled = idle && server is not null;
        AdapterBox.IsEnabled = idle;
        RefreshButton.IsEnabled = idle;

        var hotkey = _hotkey is null
            ? "Kein Hotkey verfügbar, weil alle Kombinationen von anderen Programmen belegt sind."
            : $"Sitzung sofort beenden: {_hotkey.DisplayText}.";
        var firewall = _firewall == FirewallState.Blocked
            ? " Achtung: Die Windows-Firewall blockiert LokalDesk. Erlaube die App in Windows-Sicherheit unter «Firewall- und Netzwerkschutz» › «Zugriff von App durch Firewall zulassen»."
            : string.Empty;
        FooterText.Text = hotkey + " LokalDesk ist nur erreichbar, solange dieses Fenster offen ist." + firewall;
    }

    private (string Title, string Text) DescribeNoInvitation(Invitation? invitation, ActiveSession? session, JoinRequest? pending)
    {
        if (_busy || !_initialized)
        {
            return ("Einen Moment …", "Der Server wird gestartet.");
        }

        if (_serverError is not null)
        {
            return ("Keine Verbindung möglich", _serverError);
        }

        if (session is not null)
        {
            return ("Sitzung läuft", "Link und PIN sind verbraucht. Nach dem Ende der Sitzung kannst du einen neuen Link erzeugen.");
        }

        if (pending is not null)
        {
            return ("Anfrage wartet auf dich", "Die PIN wurde richtig eingegeben und ist damit verbraucht.");
        }

        const string again = "Erzeuge einen neuen Link, wenn du jemandem Zugriff geben willst.";
        return invitation?.InvalidReason switch
        {
            InvalidReason.Expired => ("Die PIN ist abgelaufen", "Sie galt 5 Minuten. " + again),
            InvalidReason.TooManyAttempts => ("Link gesperrt", "Die PIN wurde 5-mal falsch eingegeben. " + again),
            InvalidReason.Denied => ("Anfrage abgelehnt", "Link und PIN sind verbraucht. " + again),
            InvalidReason.RequestCancelled => ("Anfrage zurückgezogen", "Die andere Person hat die Verbindung getrennt, bevor du entschieden hast. " + again),
            InvalidReason.SessionEnded => ("Sitzung beendet", "Link und PIN sind jetzt wertlos. " + again),
            _ => ("Kein gültiger Link", again),
        };
    }

    private void UpdateCountdown()
    {
        var invitation = _manager.Invitation;
        if (invitation is not { State: InvitationState.Open })
        {
            return;
        }

        var left = invitation.ExpiresAt - DateTimeOffset.UtcNow;
        if (left < TimeSpan.Zero)
        {
            left = TimeSpan.Zero;
        }

        var tries = SessionManager.MaxFailedAttempts - invitation.FailedAttempts;
        var seconds = (int)Math.Ceiling(left.TotalSeconds);
        ExpiryText.Text = $"Gilt einmal und noch {seconds / 60}:{seconds % 60:00} Minuten. Noch {tries} Fehlversuche möglich.";
    }

    private void AddLog(AuditEntry entry)
    {
        var time = entry.Time.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture);
        LogList.Items.Add($"{time}  {entry.Message}");
        LogList.ScrollIntoView(LogList.Items[^1]);
    }

    private void ShowApproval(JoinRequest request)
    {
        if (_closed || _manager.Pending?.Id != request.Id)
        {
            return;
        }

        _approval?.CloseSilently();
        var dialog = new ApprovalDialog(request.Id, request.Name, request.RemoteAddress);
        dialog.Decided += allow =>
        {
            if (allow)
            {
                _manager.Approve(request.Id);
            }
            else
            {
                _manager.Deny(request.Id);
            }
        };
        _approval = dialog;
        dialog.Show();
        dialog.Activate();
    }

    private void CloseApproval(JoinRequest request)
    {
        if (_approval is not null && _approval.RequestId == request.Id)
        {
            _approval.CloseSilently();
            _approval = null;
        }
    }

    private void OnHotkey()
    {
        if (_manager.EndSession(EndReason.Hotkey))
        {
            return;
        }

        var pending = _manager.Pending;
        if (pending is not null)
        {
            _manager.Deny(pending.Id);
        }
    }

    /// <summary>
    /// Kein Zugriff ohne anwesende Person: Wird der PC gesperrt oder der Benutzer gewechselt,
    /// endet die Sitzung, und eine offene Anfrage gilt als abgelehnt.
    /// </summary>
    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is not (SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect
            or SessionSwitchReason.RemoteDisconnect or SessionSwitchReason.SessionLogoff))
        {
            return;
        }

        _manager.EndSession(EndReason.PcLocked);
        var pending = _manager.Pending;
        if (pending is not null)
        {
            _manager.Deny(pending.Id);
        }
    }

    private void SetInternetBox(bool value)
    {
        _syncingInternetBox = true;
        InternetBox.IsChecked = value;
        _syncingInternetBox = false;
    }

    // Reagiert auf das Häkchen selbst, nicht auf den Mausklick: So wirkt es auch mit Tastatur
    // und mit Bedienhilfen wie einem Bildschirmleser.
    private void InternetBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingInternetBox || _closed)
        {
            return;
        }

        if (InternetBox.IsChecked != true)
        {
            StopTunnel("Internet-Freigabe beendet.");
            UpdateUi();
            return;
        }

        // Das Häkchen bleibt erst stehen, wenn der Tunnel wirklich gestartet ist. Die Rückfrage
        // kommt nach diesem Ereignis, damit ein Dialog die Bedienung nicht mittendrin anhält.
        SetInternetBox(false);
        Dispatcher.BeginInvoke(new Action(AskAndStartTunnel));
    }

    private void AskAndStartTunnel()
    {
        if (_closed || _server is null || _tunnel is not null || _manager.Session is not null || _manager.Pending is not null)
        {
            return;
        }

        if (!CloudflareTunnel.IsAvailable)
        {
            MessageBox.Show(this,
                "Für die Internet-Freigabe fehlt das Programm cloudflared.exe. Es muss im selben Ordner wie LokalDesk.exe liegen. " +
                "Im README steht, wie du es von der offiziellen Stelle von Cloudflare lädst.",
                "LokalDesk – Internet-Freigabe", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var answer = MessageBox.Show(this, InternetHint, "LokalDesk – Internet-Freigabe",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes || _server is null || _closed)
        {
            return;
        }

        StartTunnel(_server);
        UpdateUi();
    }

    private void StartTunnel(LanServer server)
    {
        var tunnel = new CloudflareTunnel();
        tunnel.HostReady += host => OnUi(() =>
        {
            if (!ReferenceEquals(_tunnel, tunnel) || !ReferenceEquals(_server, server))
            {
                return;
            }

            server.SetPublicHost(host);
            var stop = new CancellationTokenSource();
            _tunnelProbeStop = stop;
            _ = WaitUntilReachableAsync(tunnel, server, host, stop.Token);
            UpdateUi();
        });
        tunnel.Exited += () => OnUi(() =>
        {
            if (ReferenceEquals(_tunnel, tunnel))
            {
                StopTunnel("Internet-Freigabe beendet: Der Tunnel wurde unerwartet geschlossen.");
                UpdateUi();
            }
        });

        try
        {
            _tunnel = tunnel;
            tunnel.Start(server.BaseUrl);
            _manager.Note("Internet-Freigabe eingeschaltet, der Tunnel wird aufgebaut.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or System.IO.IOException)
        {
            _tunnel = null;
            tunnel.Dispose();
            _manager.Note("Internet-Freigabe konnte nicht gestartet werden: " + ex.Message);
        }
    }

    /// <summary>
    /// Cloudflare meldet die Adresse sofort, im Internet bekannt (DNS) ist sie aber oft erst ein
    /// bis zwei Minuten später. Darum wird die Adresse von aussen abgefragt, bis die eigene
    /// Fehlerseite durch den Tunnel zurückkommt. Erst dann zeigt das Fenster den Internet-Link,
    /// und zwar mit frischem Link-Code und frischer PIN, damit die 5 Minuten nicht schon laufen.
    /// </summary>
    private async Task WaitUntilReachableAsync(CloudflareTunnel tunnel, LanServer server, string host, CancellationToken stop)
    {
        var reached = false;
        while (!reached && !stop.IsCancellationRequested)
        {
            try
            {
                using var response = await TunnelProbe.GetAsync($"https://{host}/", HttpCompletionOption.ResponseHeadersRead, stop);
                reached = response.StatusCode == System.Net.HttpStatusCode.NotFound; // so antwortet der eigene Server
            }
            catch (HttpRequestException)
            {
                // Name noch unbekannt oder Tunnel noch nicht verbunden.
            }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested)
            {
                // Zeitüberschreitung: weiter versuchen.
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (!reached)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(3), stop);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        if (!reached || _closed || !ReferenceEquals(_tunnel, tunnel) || !ReferenceEquals(_server, server))
        {
            return;
        }

        _tunnelReachable = true;
        _manager.Note($"Internet-Freigabe aktiv: {host} (über Cloudflare).");
        if (_manager.Session is null && _manager.Pending is null)
        {
            _manager.CreateInvitation();
        }

        UpdateUi();
    }

    /// <summary>Beendet den Tunnel. Danach nimmt der Server den Tunnel-Namen nicht mehr an.</summary>
    private void StopTunnel(string? logMessage)
    {
        var tunnel = _tunnel;
        if (tunnel is null)
        {
            return;
        }

        _tunnel = null;
        _tunnelReachable = false;
        _tunnelProbeStop?.Cancel();
        _tunnelProbeStop = null;
        _server?.SetPublicHost(null);
        tunnel.Dispose();
        if (logMessage is not null)
        {
            _manager.Note(logMessage);
        }
    }

    private void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(LinkBox.Text))
        {
            return;
        }

        try
        {
            Clipboard.SetText(LinkBox.Text);
            CopiedText.Text = "Kopiert";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            // Ein anderes Programm hält die Zwischenablage gerade besetzt.
            CopiedText.Text = "Kopieren hat nicht geklappt. Bitte nochmals versuchen.";
        }

        CopiedText.Visibility = Visibility.Visible;
        _copiedTimer.Stop();
        _copiedTimer.Start();
    }

    private void NewLinkButton_Click(object sender, RoutedEventArgs e)
    {
        if (_server is not null && _manager.Session is null && _manager.Pending is null)
        {
            _manager.CreateInvitation();
        }
    }

    private void EndButton_Click(object sender, RoutedEventArgs e) => _manager.EndSession(EndReason.HostEnded);

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        var before = (AdapterBox.SelectedItem as AdapterChoice)?.Address;
        LoadAdapters();
        var after = (AdapterBox.SelectedItem as AdapterChoice)?.Address;
        if (!Equals(before, after) || _server is null)
        {
            await StartServerAsync();
        }
    }

    private async void AdapterBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_loadingAdapters && _initialized)
        {
            await StartServerAsync();
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        // Schliessen beendet alles: Sitzung, Link, PIN, Server, Hotkey. Danach läuft nichts mehr.
        _closed = true;
        _tunnel?.Dispose();
        _tunnel = null;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        _timer.Stop();
        _copiedTimer.Stop();
        _manager.Shutdown();
        _injector.Enabled = false;
        _overlay.Hide();
        _approval?.CloseSilently();
        _approval = null;
        _hotkey?.Dispose();
        _hotkey = null;

        var server = _server;
        _server = null;
        if (server is not null)
        {
            try
            {
                Task.Run(() => server.DisposeAsync().AsTask()).Wait(TimeSpan.FromSeconds(4));
            }
            catch (AggregateException)
            {
                // Der Prozess endet gleich ohnehin und nimmt den Server mit.
            }
        }
    }

    private void OnUi(Action action)
    {
        if (_closed)
        {
            return;
        }

        if (Dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            Dispatcher.BeginInvoke(action);
        }
    }
}
