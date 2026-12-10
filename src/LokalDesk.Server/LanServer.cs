using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using LokalDesk.Core.Input;
using LokalDesk.Core.Protocol;
using LokalDesk.Core.Sessions;
using LokalDesk.Core.Transport;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LokalDesk.Server;

/// <summary>
/// Der eingebettete Webserver. Er lauscht nur auf der gewählten Adresse und einem zufälligen
/// Port, liefert die Browser-Seite aus und nimmt genau einen WebSocket-Pfad entgegen.
/// </summary>
public sealed class LanServer : IAsyncDisposable
{
    /// <summary>So viele Browser dürfen gleichzeitig vor der PIN-Eingabe stehen.</summary>
    private const int MaxWaitingConnections = 8;

    private static readonly object TunnelHostKey = new();
    private static readonly TimeSpan HandshakeLimit = TimeSpan.FromMinutes(10);
    private static readonly string PageHtml = LoadResource("page.index.html");
    private static readonly string InvalidHtml = LoadResource("page.invalid.html");

    private readonly SessionManager _manager;
    private readonly RemoteSessionRunner _runner;
    private readonly Func<IFrameEncoder> _encoderFactory;
    private readonly ConcurrentDictionary<WsConnection, byte> _waiting = new();
    private readonly CancellationTokenSource _stopping = new();
    private WebApplication? _app;
    private string _authority = string.Empty;
    private volatile string? _publicHost;

    private LanServer(SessionManager manager, Func<IScreenSource> screenFactory, Func<IFrameEncoder> encoderFactory, IInputSink input)
    {
        _manager = manager;
        _encoderFactory = encoderFactory;
        _runner = new RemoteSessionRunner(screenFactory, input);
    }

    public IPAddress Address { get; private set; } = IPAddress.None;

    public int Port { get; private set; }

    /// <summary>Adresse ohne Pfad, zum Beispiel http://192.168.1.20:51234</summary>
    public string BaseUrl => "http://" + _authority;

    public string LinkFor(string token) => $"{BaseUrl}/s/{token}";

    /// <summary>
    /// Hostname eines laufenden Tunnels (Internet-Freigabe) oder null. Nur solange er gesetzt ist,
    /// nimmt der Server Anfragen unter diesem Namen an, und nur vom Tunnel-Programm auf diesem PC.
    /// </summary>
    public string? PublicHost => _publicHost;

    /// <summary>Link über den Tunnel, zum Beispiel https://name.trycloudflare.com/s/Code, sonst null.</summary>
    public string? PublicLinkFor(string token) => _publicHost is { } host ? $"https://{host}/s/{token}" : null;

    /// <summary>Schaltet die Internet-Freigabe für einen Tunnel-Hostnamen ein oder mit null wieder aus.</summary>
    public void SetPublicHost(string? host)
    {
        if (host is not null && !QuickTunnel.IsValidHost(host))
        {
            throw new ArgumentException("Kein gültiger Tunnel-Hostname.", nameof(host));
        }

        _publicHost = host;
    }

    public static async Task<LanServer> StartAsync(
        IPAddress address, SessionManager manager, Func<IScreenSource> screenFactory,
        Func<IFrameEncoder> encoderFactory, IInputSink input)
    {
        var server = new LanServer(manager, screenFactory, encoderFactory, input);
        Exception? lastError = null;
        for (var attempt = 0; attempt < 20; attempt++)
        {
            // Zufälliger Port aus dem Bereich, den Windows für kurzlebige Verbindungen vorsieht.
            var port = RandomNumberGenerator.GetInt32(49152, 65536);
            try
            {
                await server.StartOnAsync(address, port).ConfigureAwait(false);
                manager.InvitationInvalidated += server.OnInvitationInvalidated;
                return server;
            }
            catch (IOException ex)
            {
                lastError = ex; // Port belegt: nächsten versuchen.
            }
            catch (SocketException ex) when (ex.SocketErrorCode is SocketError.AccessDenied or SocketError.AddressAlreadyInUse)
            {
                // Windows hält manche Portbereiche für sich reserviert (zum Beispiel für Hyper-V
                // oder WSL). Dort darf niemand lauschen: nächsten Port versuchen.
                lastError = ex;
            }
        }

        throw new IOException("Es konnte kein freier Port gefunden werden.", lastError);
    }

    public async ValueTask DisposeAsync()
    {
        _manager.InvitationInvalidated -= OnInvitationInvalidated;
        _stopping.Cancel();
        foreach (var connection in _waiting.Keys)
        {
            connection.Abort();
        }

        var app = _app;
        _app = null;
        if (app is not null)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await app.StopAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }

            await app.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task StartOnAsync(IPAddress address, int port)
    {
        // Bewusst der leere Builder: Er liest weder appsettings.json noch Umgebungsvariablen.
        // So kann nichts von aussen weitere Adressen oder Ports dazukonfigurieren.
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.Logging.ClearProviders();
        builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(2));
        builder.WebHost.UseKestrelCore();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.MaxRequestBodySize = 0;
            options.Limits.MaxRequestHeadersTotalSize = 16 * 1024;
            options.Limits.MaxConcurrentConnections = 64;
            options.Limits.MaxConcurrentUpgradedConnections = 16;

            // Nur diese eine Adresse. Nicht 0.0.0.0, nicht localhost, kein IPv6.
            options.Listen(address, port);
        });

        var app = builder.Build();
        var authority = $"{address}:{port}";

        app.Use(async (context, next) =>
        {
            // Anfragen unter einem fremden Hostnamen (DNS-Rebinding) werden nicht bedient.
            // Erlaubt sind die eigene Adresse und, solange die Internet-Freigabe läuft, der Name
            // des Tunnels. Unter dem Tunnel-Namen darf nur das Tunnel-Programm auf diesem PC
            // anklopfen, sonst könnte jemand im LAN eine Internet-Adresse vortäuschen.
            var host = context.Request.Host.Value;
            var publicHost = _publicHost;
            if (publicHost is not null && string.Equals(host, publicHost, StringComparison.OrdinalIgnoreCase))
            {
                var remote = context.Connection.RemoteIpAddress;
                if (remote is null || !(remote.Equals(address) || IPAddress.IsLoopback(remote)))
                {
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                    return;
                }

                context.Items[TunnelHostKey] = publicHost;
            }
            else if (!string.Equals(host, authority, StringComparison.OrdinalIgnoreCase))
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            var headers = context.Response.Headers;
            headers["X-Content-Type-Options"] = "nosniff";
            headers["X-Frame-Options"] = "DENY";
            headers["Referrer-Policy"] = "no-referrer";
            headers["Cache-Control"] = "no-store";
            await next(context).ConfigureAwait(false);
        });

        app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(15) });

        // Es gibt genau zwei Pfade: /s/<Code> (die Seite) und /s/<Code>/ws (der WebSocket).
        app.Run(context =>
        {
            var parts = (context.Request.Path.Value ?? string.Empty)
                .Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (HttpMethods.IsGet(context.Request.Method) && parts.Length >= 2 && parts[0] == "s")
            {
                if (parts.Length == 2)
                {
                    return ServePageAsync(context, parts[1]);
                }

                if (parts.Length == 3 && parts[2] == "ws")
                {
                    return ServeSocketAsync(context, parts[1]);
                }
            }

            return WriteHtmlAsync(context, StatusCodes.Status404NotFound, InvalidHtml);
        });

        try
        {
            await app.StartAsync().ConfigureAwait(false);
        }
        catch
        {
            await app.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        _app = app;
        _authority = authority;
        Address = address;
        Port = port;
    }

    private Task ServePageAsync(HttpContext context, string token)
    {
        // Für falsche, abgelaufene und verbrauchte Links kommt dieselbe Antwort.
        return _manager.IsLinkOpen(token)
            ? WriteHtmlAsync(context, StatusCodes.Status200OK, PageHtml)
            : WriteHtmlAsync(context, StatusCodes.Status404NotFound, InvalidHtml);
    }

    private Task WriteHtmlAsync(HttpContext context, int status, string html)
    {
        // Skript und Stil stehen in der Seite selbst und sind nur mit diesem Einmalwert erlaubt.
        var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        context.Response.StatusCode = status;
        context.Response.ContentType = "text/html; charset=utf-8";
        var socketSource = TunnelHost(context) is { } tunnelHost ? $"wss://{tunnelHost}" : $"ws://{_authority}";
        context.Response.Headers["Content-Security-Policy"] =
            $"default-src 'none'; script-src 'nonce-{nonce}'; style-src 'nonce-{nonce}'; " +
            $"img-src data: blob:; connect-src {socketSource}; " +
            "base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
        return context.Response.WriteAsync(html.Replace("__NONCE__", nonce, StringComparison.Ordinal), Encoding.UTF8);
    }

    private async Task ServeSocketAsync(HttpContext context, string token)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        // Nur die eigene Seite darf den WebSocket öffnen, keine fremde Website im selben Browser.
        var viaTunnel = TunnelHost(context);
        var expectedOrigin = viaTunnel is null ? BaseUrl : "https://" + viaTunnel;
        if (!string.Equals(context.Request.Headers.Origin.ToString(), expectedOrigin, StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        if (!_manager.IsLinkOpen(token))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        if (_waiting.Count >= MaxWaitingConnections)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }

        var remoteAddress = viaTunnel is null
            ? context.Connection.RemoteIpAddress?.ToString() ?? "unbekannt"
            : InternetAddress(context);
        using var socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
        var connection = new WsConnection(socket);
        using var pumpStop = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token, context.RequestAborted);
        connection.Start(pumpStop.Token);
        try
        {
            await HandleConnectionAsync(connection, token, remoteAddress).ConfigureAwait(false);
        }
        catch (Exception ex) when (WsConnection.IsConnectionEnd(ex))
        {
        }
        finally
        {
            _waiting.TryRemove(connection, out _);
            await connection.CloseAsync().ConfigureAwait(false);
            pumpStop.Cancel();
            await connection.Completion.ConfigureAwait(false);
        }
    }

    private async Task HandleConnectionAsync(WsConnection connection, string token, string remoteAddress)
    {
        // ---- 1. PIN-Eingabe ----
        _waiting[connection] = 0;

        // Der Link kann genau zwischen Verbindungsaufbau und Anmeldung hier entwertet worden sein.
        // Dann hat der Rauswurf diese Verbindung noch nicht gekannt, also hier nachholen.
        if (!_manager.IsLinkOpen(token))
        {
            await connection.TrySendTextAsync(ServerMessages.Invalid).ConfigureAwait(false);
            return;
        }

        JoinRequest? request = null;
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token))
        {
            limit.CancelAfter(HandshakeLimit);
            while (request is null)
            {
                if (!await connection.Incoming.WaitToReadAsync(limit.Token).ConfigureAwait(false))
                {
                    return; // Browser weg oder Link entwertet.
                }

                if (!connection.Incoming.TryRead(out var message) || message.Type != ClientMessageType.Hello)
                {
                    continue;
                }

                // Während der Prüfung gehört diese Verbindung nicht zu den Wartenden. Sonst würde
                // sie beim fünften Fehlversuch hinausgeworfen, bevor sie ihre Antwort bekommt.
                _waiting.TryRemove(connection, out _);
                var result = _manager.SubmitPin(token, message.Name, message.Pin, remoteAddress);
                switch (result.Status)
                {
                    case JoinStatus.Accepted:
                        request = result.Request;
                        continue;
                    case JoinStatus.WrongPin:
                        await connection.SendTextAsync(ServerMessages.WrongPin(result.AttemptsLeft), limit.Token).ConfigureAwait(false);
                        if (result.AttemptsLeft <= 0)
                        {
                            return;
                        }

                        break;
                    case JoinStatus.InvalidName:
                        await connection.SendTextAsync(ServerMessages.InvalidName, limit.Token).ConfigureAwait(false);
                        break;
                    default:
                        await connection.TrySendTextAsync(ServerMessages.Invalid).ConfigureAwait(false);
                        return;
                }

                // Neuer Versuch möglich: wieder einreihen und prüfen, ob der Link inzwischen noch gilt.
                _waiting[connection] = 0;
                if (!_manager.IsLinkOpen(token))
                {
                    await connection.TrySendTextAsync(ServerMessages.Invalid).ConfigureAwait(false);
                    return;
                }
            }
        }

        if (request is null)
        {
            return;
        }

        // ---- 2. Warten auf «Erlauben» oder «Ablehnen» am PC ----
        ActiveSession? session;
        try
        {
            await connection.SendTextAsync(ServerMessages.Waiting, _stopping.Token).ConfigureAwait(false);
            while (!request.Decision.IsCompleted)
            {
                var readable = connection.Incoming.WaitToReadAsync(_stopping.Token).AsTask();
                var finished = await Task.WhenAny(request.Decision, readable).ConfigureAwait(false);
                if (finished == request.Decision)
                {
                    break;
                }

                if (!await readable.ConfigureAwait(false))
                {
                    _manager.CancelRequest(request.Id); // Browser geschlossen.
                    break;
                }

                connection.Incoming.TryRead(out _); // Vor der Bestätigung zählt keine Eingabe.
            }

            session = await request.Decision.ConfigureAwait(false);
        }
        catch
        {
            _manager.CancelRequest(request.Id);
            throw;
        }

        if (session is null)
        {
            await connection.TrySendTextAsync(ServerMessages.Denied).ConfigureAwait(false);
            return;
        }

        // ---- 3. Sitzung ----
        using var transport = new JpegWebSocketTransport(connection, _encoderFactory());
        try
        {
            await connection.SendTextAsync(ServerMessages.Start, session.Ended).ConfigureAwait(false);
            await _runner.RunAsync(transport, session.Ended).ConfigureAwait(false);
        }
        finally
        {
            // Wenn der Browser weg ist, endet die Sitzung. War sie schon beendet, passiert nichts.
            _manager.EndSession(session.Id, EndReason.RemoteDisconnected);
        }

        var reason = session.EndReason == EndReason.RemoteDisconnected ? "closed" : "host";
        await connection.TrySendTextAsync(ServerMessages.End(reason)).ConfigureAwait(false);
    }

    /// <summary>Sobald ein Link wertlos ist, fliegen alle Browser raus, die noch bei der PIN-Eingabe stehen.</summary>
    private void OnInvitationInvalidated(Invitation invitation)
    {
        foreach (var connection in _waiting.Keys)
        {
            _ = KickAsync(connection);
        }
    }

    private static async Task KickAsync(WsConnection connection)
    {
        await connection.TrySendTextAsync(ServerMessages.Invalid).ConfigureAwait(false);
        await connection.CloseAsync().ConfigureAwait(false);
    }

    private static string? TunnelHost(HttpContext context) => context.Items[TunnelHostKey] as string;

    /// <summary>
    /// Über den Tunnel kommt jede Verbindung vom Tunnel-Programm auf diesem PC. Die Adresse der
    /// Person im Internet reicht Cloudflare in einer Kopfzeile durch.
    /// </summary>
    private static string InternetAddress(HttpContext context)
    {
        var header = context.Request.Headers["Cf-Connecting-Ip"].ToString();
        return IPAddress.TryParse(header, out var ip) ? $"{ip} über Internet" : "über Internet";
    }

    private static string LoadResource(string name)
    {
        using var stream = typeof(LanServer).Assembly.GetManifestResourceStream(name)
                           ?? throw new InvalidOperationException($"Eingebettete Seite fehlt: {name}");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
