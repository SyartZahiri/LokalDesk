using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Channels;
using LokalDesk.Core.Input;
using LokalDesk.Core.Sessions;
using LokalDesk.Core.Transport;
using LokalDesk.Server;
using Xunit;

namespace LokalDesk.Tests;

/// <summary>
/// Der ganze Weg über den echten Webserver und echte WebSockets, so wie ihn ein Browser geht.
/// Nur Bildschirm und Eingabe sind ersetzt, damit die Tests nichts am PC anfassen.
/// </summary>
public sealed class ServerIntegrationTests : IAsyncLifetime
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private readonly SessionManager _manager = new();
    private readonly FakeScreen.State _screen = new();
    private readonly RecordingSink _sink = new();
    private readonly HttpClient _http = new();
    private LanServer _server = null!;
    private Invitation _invitation = null!;

    public async Task InitializeAsync()
    {
        _server = await LanServer.StartAsync(
            IPAddress.Loopback, _manager, () => new FakeScreen(_screen), () => new FakeEncoder(), _sink);
        _invitation = _manager.CreateInvitation();
    }

    public async Task DisposeAsync()
    {
        _manager.Shutdown();
        await _server.DisposeAsync();
        _http.Dispose();
    }

    // ---------- Seite und Abschottung ----------

    [Fact]
    public async Task Seite_KommtNurFuerDenGueltigenLink()
    {
        using var ok = await _http.GetAsync(_server.LinkFor(_invitation.Token));
        var html = await ok.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Contains("<canvas", html);
        Assert.DoesNotContain("__NONCE__", html);
        Assert.DoesNotContain(_invitation.Token, html);
        Assert.DoesNotContain("\"pin\":\"", html); // die Seite kennt die PIN nicht
        Assert.Contains("default-src 'none'", string.Join(" ", ok.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal("no-referrer", string.Join(" ", ok.Headers.GetValues("Referrer-Policy")));

        using var wrong = await _http.GetAsync(_server.LinkFor("falscherCode"));
        Assert.Equal(HttpStatusCode.NotFound, wrong.StatusCode);

        using var root = await _http.GetAsync(_server.BaseUrl + "/");
        Assert.Equal(HttpStatusCode.NotFound, root.StatusCode);
    }

    [Fact]
    public async Task Seite_LaedtNichtsVonAussen()
    {
        var html = await _http.GetStringAsync(_server.LinkFor(_invitation.Token));

        Assert.DoesNotContain("src=\"http", html);
        Assert.DoesNotContain("href=\"http", html);
        Assert.DoesNotContain("@import", html);
        Assert.DoesNotContain("url(", html);

        // Der einzige <link> ist das Symbol, und das steht als data:-Adresse in der Seite selbst.
        var links = System.Text.RegularExpressions.Regex.Matches(html, "<link[^>]*>");
        var icon = Assert.Single(links);
        Assert.StartsWith("<link rel=\"icon\" type=\"image/svg+xml\" href=\"data:image/svg+xml,", icon.Value);
    }

    [Fact]
    public async Task AuchDieSeiteFuerUngueltigeLinks_HatDasSymbolUndLaedtNichtsVonAussen()
    {
        using var response = await _http.GetAsync(_server.LinkFor("falscherCode"));
        var html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain("src=\"http", html);
        Assert.DoesNotContain("href=\"http", html);
        var icon = Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "<link[^>]*>"));
        Assert.StartsWith("<link rel=\"icon\" type=\"image/svg+xml\" href=\"data:image/svg+xml,", icon.Value);
        Assert.Contains("img-src data:", string.Join(" ", response.Headers.GetValues("Content-Security-Policy")));
    }

    [Fact]
    public async Task FremderHostname_WirdNichtBedient()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, _server.LinkFor(_invitation.Token));
        request.Headers.Host = "boese.example";
        using var response = await _http.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("http://boese.example")]
    [InlineData(null)]
    public async Task WebSocket_VonFremderSeite_WirdAbgewiesen(string? origin)
    {
        using var socket = new ClientWebSocket();
        if (origin is not null)
        {
            socket.Options.SetRequestHeader("Origin", origin);
        }

        await Assert.ThrowsAsync<WebSocketException>(() => socket.ConnectAsync(SocketUri(_invitation.Token), CancellationToken.None));
    }

    // ---------- Internet-Freigabe (Tunnel) ----------

    private const string TunnelHost = "stille-wolke-1234.trycloudflare.com";

    [Fact]
    public async Task TunnelName_OhneFreigabe_WirdNichtBedient()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, _server.LinkFor(_invitation.Token));
        request.Headers.Host = TunnelHost;
        using var response = await _http.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Null(_server.PublicLinkFor(_invitation.Token));
    }

    [Fact]
    public async Task TunnelName_MitFreigabe_BekommtDieSeiteMitVerschluesseltemWebSocket()
    {
        _server.SetPublicHost(TunnelHost);
        using var request = new HttpRequestMessage(HttpMethod.Get, _server.LinkFor(_invitation.Token));
        request.Headers.Host = TunnelHost;
        using var response = await _http.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var policy = string.Join(" ", response.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains($"connect-src wss://{TunnelHost};", policy);
        Assert.DoesNotContain("ws://", policy);
        Assert.Equal($"https://{TunnelHost}/s/{_invitation.Token}", _server.PublicLinkFor(_invitation.Token));

        // Die Adresse im LAN geht weiterhin, und nach dem Abschalten ist der Tunnel-Name wieder fremd.
        using var lan = await _http.GetAsync(_server.LinkFor(_invitation.Token));
        Assert.Equal(HttpStatusCode.OK, lan.StatusCode);
        Assert.Contains("connect-src ws://", string.Join(" ", lan.Headers.GetValues("Content-Security-Policy")));

        _server.SetPublicHost(null);
        using var again = new HttpRequestMessage(HttpMethod.Get, _server.LinkFor(_invitation.Token));
        again.Headers.Host = TunnelHost;
        using var closed = await _http.SendAsync(again);
        Assert.Equal(HttpStatusCode.BadRequest, closed.StatusCode);
    }

    [Fact]
    public async Task UeberDenTunnel_GeltenPinUndBestaetigung_UndDieInternetAdresseStehtImDialog()
    {
        _server.SetPublicHost(TunnelHost);
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Host", TunnelHost);
        socket.Options.SetRequestHeader("Origin", "https://" + TunnelHost);
        socket.Options.SetRequestHeader("Cf-Connecting-Ip", "203.0.113.7");
        using var limit = new CancellationTokenSource(Timeout);
        await socket.ConnectAsync(SocketUri(_invitation.Token), limit.Token);
        using var client = new TestClient(socket);

        await SendAsync(client, Hello("Max", WrongPin));
        Assert.Equal("""{"t":"pin_wrong","left":4}""", await ReceiveTextAsync(client));
        await SendAsync(client, Hello("Max", _invitation.Pin));
        Assert.Equal("""{"t":"waiting"}""", await ReceiveTextAsync(client));

        var pending = _manager.Pending!;
        Assert.Equal("203.0.113.7 über Internet", pending.RemoteAddress);
        Assert.Null(await TryReceiveAsync(client, TimeSpan.FromMilliseconds(300))); // ohne «Erlauben» kein Bild
        Assert.NotNull(_manager.Approve(pending.Id));
        Assert.Equal("""{"t":"start"}""", await ReceiveTextAsync(client));
    }

    [Theory]
    [InlineData("http://stille-wolke-1234.trycloudflare.com")] // unverschlüsselt
    [InlineData("https://andere-wolke.trycloudflare.com")]      // fremder Tunnel
    [InlineData(null)]                                          // LAN-Adresse als Herkunft
    public async Task UeberDenTunnel_MitFalscherHerkunft_WirdAbgewiesen(string? origin)
    {
        _server.SetPublicHost(TunnelHost);
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Host", TunnelHost);
        socket.Options.SetRequestHeader("Origin", origin ?? _server.BaseUrl);

        await Assert.ThrowsAsync<WebSocketException>(() => socket.ConnectAsync(SocketUri(_invitation.Token), CancellationToken.None));
    }

    [Theory]
    [InlineData("boese.example")]
    [InlineData("trycloudflare.com")]
    [InlineData("a.b.trycloudflare.com")]
    [InlineData("x.trycloudflare.com.boese.example")]
    [InlineData("X.trycloudflare.com:8080")]
    public void AlsTunnelName_GiltNurEinNameDirektUnterTrycloudflare(string host)
    {
        Assert.Throws<ArgumentException>(() => _server.SetPublicHost(host));
        Assert.Null(_server.PublicHost);
    }

    [Fact]
    public async Task WebSocket_MitFalschemLinkCode_WirdAbgewiesen()
    {
        using var socket = NewSocket();
        await Assert.ThrowsAsync<WebSocketException>(() => socket.ConnectAsync(SocketUri("falscherCode"), CancellationToken.None));
    }

    [Fact]
    public async Task Server_LauschtNurAufDerGewaehltenAdresse()
    {
        // Der Server läuft im Test auf 127.0.0.1. Über eine andere Adresse desselben Rechners
        // darf er nicht erreichbar sein.
        var other = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(u => u.Address)
            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a));
        if (other is null)
        {
            return; // Kein Netzwerk vorhanden, nichts zu prüfen.
        }

        using var client = new TcpClient();
        await Assert.ThrowsAnyAsync<SocketException>(async () =>
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try
            {
                await client.ConnectAsync(other, _server.Port, limit.Token);
            }
            catch (OperationCanceledException)
            {
                throw new SocketException((int)SocketError.TimedOut);
            }
        });
    }

    // ---------- PIN ----------

    [Fact]
    public async Task FalschePin_DannRichtigePin_DannWarten()
    {
        using var socket = await ConnectAsync();

        await SendAsync(socket, Hello("Max", WrongPin));
        Assert.Equal("""{"t":"pin_wrong","left":4}""", await ReceiveTextAsync(socket));
        Assert.Null(_manager.Pending);

        await SendAsync(socket, Hello("Max", _invitation.Pin));
        Assert.Equal("""{"t":"waiting"}""", await ReceiveTextAsync(socket));

        var pending = _manager.Pending;
        Assert.NotNull(pending);
        Assert.Equal("Max", pending!.Name);
        Assert.Equal("127.0.0.1", pending.RemoteAddress);
        Assert.Null(_manager.Session);
    }

    [Fact]
    public async Task FuenfFalschePins_SperrenDenLink()
    {
        using var socket = await ConnectAsync();
        using var bystander = await ConnectAsync();

        for (var left = 4; left >= 1; left--)
        {
            await SendAsync(socket, Hello("Max", WrongPin));
            Assert.Equal($$"""{"t":"pin_wrong","left":{{left}}}""", await ReceiveTextAsync(socket));
        }

        // Der fünfte Fehlversuch bekommt noch seine Antwort, dann ist Schluss.
        await SendAsync(socket, Hello("Max", WrongPin));
        Assert.Equal("""{"t":"pin_wrong","left":0}""", await ReceiveTextAsync(socket));

        // Auch ein zweiter Browser, der noch vor der PIN-Eingabe steht, fliegt raus.
        Assert.Equal("""{"t":"invalid"}""", await ReceiveTextAsync(bystander));
        await WaitUntilAsync(() => _invitation.State == InvitationState.Invalid);
        Assert.Equal(InvalidReason.TooManyAttempts, _invitation.InvalidReason);

        using var page = await _http.GetAsync(_server.LinkFor(_invitation.Token));
        Assert.Equal(HttpStatusCode.NotFound, page.StatusCode);

        using var late = NewSocket();
        await Assert.ThrowsAsync<WebSocketException>(() => late.ConnectAsync(SocketUri(_invitation.Token), CancellationToken.None));
    }

    // ---------- Bestätigung ----------

    [Fact]
    public async Task OhneErlauben_KommtKeinBildUndKeineEingabeAn()
    {
        using var socket = await ConnectAsync();
        await SendAsync(socket, Hello("Max", _invitation.Pin));
        Assert.Equal("""{"t":"waiting"}""", await ReceiveTextAsync(socket));

        await SendAsync(socket, """{"t":"mm","x":0.5,"y":0.5}""");
        await SendAsync(socket, """{"t":"kd","c":"KeyA"}""");
        await SendAsync(socket, """{"t":"ack"}""");

        Assert.Null(await TryReceiveAsync(socket, TimeSpan.FromMilliseconds(600)));
        Assert.Empty(_sink.Events);
        Assert.Equal(0, _screen.Captures);
    }

    [Fact]
    public async Task Ablehnen_BeendetDieAnfrage_UndDerLinkIstWertlos()
    {
        using var socket = await ConnectAsync();
        await SendAsync(socket, Hello("Max", _invitation.Pin));
        Assert.Equal("""{"t":"waiting"}""", await ReceiveTextAsync(socket));

        Assert.True(_manager.Deny(_manager.Pending!.Id));

        Assert.Equal("""{"t":"denied"}""", await ReceiveTextAsync(socket));
        Assert.Null(_manager.Session);
        Assert.Equal(0, _screen.Captures);
        using var page = await _http.GetAsync(_server.LinkFor(_invitation.Token));
        Assert.Equal(HttpStatusCode.NotFound, page.StatusCode);
    }

    [Fact]
    public async Task BrowserGehtVorDerEntscheidung_AnfrageVerschwindet()
    {
        using var socket = await ConnectAsync();
        await SendAsync(socket, Hello("Max", _invitation.Pin));
        Assert.Equal("""{"t":"waiting"}""", await ReceiveTextAsync(socket));
        var request = _manager.Pending!;

        socket.Abort();

        await WaitUntilAsync(() => _manager.Pending is null);
        Assert.Null(_manager.Approve(request.Id));
        Assert.Null(_manager.Session);
        Assert.Equal(InvalidReason.RequestCancelled, _invitation.InvalidReason);
    }

    // ---------- Sitzung ----------

    [Fact]
    public async Task Sitzung_BildNurNachBestaetigung_EingabenKommenAn_BeendenTrennt()
    {
        using var socket = await StartSessionAsync();

        // Erstes Bild: ein JPEG.
        var first = await ReceiveBinaryAsync(socket);
        Assert.True(first.Length > 100);
        Assert.Equal(0xFF, first[0]);
        Assert.Equal(0xD8, first[1]);

        // Ohne Bestätigung kommt kein weiteres Bild, auch wenn sich der Bildschirm ändert.
        _screen.Change();
        Assert.Null(await TryReceiveAsync(socket, TimeSpan.FromMilliseconds(500)));

        // Nach der Bestätigung kommt genau das nächste.
        await SendAsync(socket, """{"t":"ack"}""");
        var second = await ReceiveBinaryAsync(socket);
        Assert.Equal(0xD8, second[1]);
        Assert.NotEqual(first[5], second[5]); // wirklich das geänderte Bild

        // Bestätigt, aber nichts geändert: kein Bild.
        await SendAsync(socket, """{"t":"ack"}""");
        Assert.Null(await TryReceiveAsync(socket, TimeSpan.FromMilliseconds(500)));

        // Eingaben kommen in der richtigen Reihenfolge an.
        await SendAsync(socket, """{"t":"mm","x":0.5,"y":0.25}""");
        await SendAsync(socket, """{"t":"md","b":0,"x":0.5,"y":0.25}""");
        await SendAsync(socket, """{"t":"mu","b":0,"x":0.5,"y":0.25}""");
        await SendAsync(socket, """{"t":"kd","c":"KeyA"}""");
        await SendAsync(socket, """{"t":"ku","c":"KeyA"}""");
        await WaitUntilAsync(() => _sink.Events.Count >= 5);
        Assert.Equal(
            new[] { InputKind.MouseMove, InputKind.MouseDown, InputKind.MouseUp, InputKind.KeyDown, InputKind.KeyUp },
            _sink.Events.Select(e => e.Kind).ToArray());
        Assert.Equal(new InputEvent(InputKind.MouseMove, 0.5, 0.25), _sink.Events.First());

        // Am PC beenden: Browser wird informiert, danach ist alles zu.
        Assert.True(_manager.EndSession(EndReason.HostEnded));
        Assert.Equal("""{"t":"end","r":"host"}""", await ReceiveTextAsync(socket));
        await WaitUntilAsync(() => _sink.ReleaseAllCalls > 0);
        Assert.Null(_manager.Session);

        var eventsAtEnd = _sink.Events.Count;
        try
        {
            await SendAsync(socket, """{"t":"kd","c":"KeyB"}""");
        }
        catch (Exception)
        {
            // Die Verbindung ist schon zu. Genau das soll so sein.
        }

        await Task.Delay(300);
        Assert.Equal(eventsAtEnd, _sink.Events.Count);

        using var page = await _http.GetAsync(_server.LinkFor(_invitation.Token));
        Assert.Equal(HttpStatusCode.NotFound, page.StatusCode);
    }

    [Fact]
    public async Task BrowserWeg_BeendetDieSitzung()
    {
        using var socket = await StartSessionAsync();
        await ReceiveBinaryAsync(socket);
        var session = _manager.Session!;

        socket.Abort();

        await WaitUntilAsync(() => _manager.Session is null);
        await WaitUntilAsync(() => session.Ended.IsCancellationRequested);
        Assert.Equal(EndReason.RemoteDisconnected, session.EndReason);
        Assert.Equal(InvitationState.Invalid, _invitation.State);
    }

    [Fact]
    public async Task Trennen_ImBrowser_BeendetDieSitzung()
    {
        using var socket = await StartSessionAsync();
        await ReceiveBinaryAsync(socket);

        await SendAsync(socket, """{"t":"bye"}""");

        await WaitUntilAsync(() => _manager.Session is null);
        await WaitUntilAsync(() =>
            _manager.Log.Snapshot().Any(e => e.Message.StartsWith("Getrennt") && e.Message.Contains("Max")));
    }

    [Fact]
    public async Task WaehrendDerSitzung_KommtKeinZweiterBrowserHinein()
    {
        using var socket = await StartSessionAsync();
        await ReceiveBinaryAsync(socket);

        using var page = await _http.GetAsync(_server.LinkFor(_invitation.Token));
        Assert.Equal(HttpStatusCode.NotFound, page.StatusCode);

        using var second = NewSocket();
        await Assert.ThrowsAsync<WebSocketException>(() => second.ConnectAsync(SocketUri(_invitation.Token), CancellationToken.None));
        Assert.NotNull(_manager.Session);
    }

    [Fact]
    public async Task NeuerLink_WaehrendWartenderBrowser_WirftSieHinaus()
    {
        using var socket = await ConnectAsync();

        var next = _manager.CreateInvitation();

        Assert.Equal("""{"t":"invalid"}""", await ReceiveTextAsync(socket));
        Assert.NotEqual(_invitation.Token, next.Token);
    }

    // ---------- Hilfen ----------

    private string WrongPin => _invitation.Pin == "000000" ? "000001" : "000000";

    private static string Hello(string name, string pin) => $$"""{"t":"hello","name":"{{name}}","pin":"{{pin}}"}""";

    private Uri SocketUri(string token) => new($"ws://{_server.Address}:{_server.Port}/s/{token}/ws");

    private ClientWebSocket NewSocket()
    {
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Origin", _server.BaseUrl);
        return socket;
    }

    private async Task<TestClient> ConnectAsync()
    {
        var socket = NewSocket();
        using var limit = new CancellationTokenSource(Timeout);
        await socket.ConnectAsync(SocketUri(_invitation.Token), limit.Token);
        return new TestClient(socket);
    }

    private async Task<TestClient> StartSessionAsync()
    {
        var client = await ConnectAsync();
        await SendAsync(client, Hello("Max", _invitation.Pin));
        Assert.Equal("""{"t":"waiting"}""", await ReceiveTextAsync(client));
        Assert.NotNull(_manager.Approve(_manager.Pending!.Id));
        Assert.Equal("""{"t":"start"}""", await ReceiveTextAsync(client));
        return client;
    }

    private static async Task SendAsync(TestClient client, string json)
    {
        using var limit = new CancellationTokenSource(Timeout);
        await client.Socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, limit.Token);
    }

    private static async Task<string> ReceiveTextAsync(TestClient client)
    {
        var message = await client.TryReceiveAsync(Timeout) ?? throw new TimeoutException("Keine Nachricht erhalten.");
        Assert.Equal(WebSocketMessageType.Text, message.Type);
        return Encoding.UTF8.GetString(message.Data);
    }

    private static async Task<byte[]> ReceiveBinaryAsync(TestClient client)
    {
        var message = await client.TryReceiveAsync(Timeout) ?? throw new TimeoutException("Kein Bild erhalten.");
        Assert.Equal(WebSocketMessageType.Binary, message.Type);
        return message.Data;
    }

    private static Task<(WebSocketMessageType Type, byte[] Data)?> TryReceiveAsync(TestClient client, TimeSpan wait) =>
        client.TryReceiveAsync(wait);

    /// <summary>
    /// Ein Test-Browser. Er liest im Hintergrund alles mit, damit ein Test auch prüfen kann,
    /// dass eine Zeit lang nichts kommt, ohne die Verbindung dabei zu beschädigen.
    /// </summary>
    private sealed class TestClient : IDisposable
    {
        private readonly Channel<(WebSocketMessageType Type, byte[] Data)> _messages =
            Channel.CreateUnbounded<(WebSocketMessageType, byte[])>();

        public TestClient(ClientWebSocket socket)
        {
            Socket = socket;
            _ = Task.Run(PumpAsync);
        }

        public ClientWebSocket Socket { get; }

        /// <summary>Die nächste Nachricht, Lebenszeichen ausgenommen. null bei Zeitablauf oder Ende.</summary>
        public async Task<(WebSocketMessageType Type, byte[] Data)?> TryReceiveAsync(TimeSpan wait)
        {
            using var limit = new CancellationTokenSource(wait);
            try
            {
                return await _messages.Reader.ReadAsync(limit.Token);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (ChannelClosedException)
            {
                return null;
            }
        }

        public void Abort() => Socket.Abort();

        public void Dispose() => Socket.Dispose();

        private async Task PumpAsync()
        {
            var buffer = new byte[64 * 1024];
            try
            {
                while (true)
                {
                    using var data = new MemoryStream();
                    WebSocketReceiveResult result;
                    do
                    {
                        result = await Socket.ReceiveAsync(buffer, CancellationToken.None);
                        if (result.MessageType == WebSocketMessageType.Close)
                        {
                            // Wie ein Browser: den Abschied bestätigen.
                            await Socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
                            return;
                        }

                        data.Write(buffer, 0, result.Count);
                    }
                    while (!result.EndOfMessage);

                    var bytes = data.ToArray();
                    if (result.MessageType == WebSocketMessageType.Text &&
                        Encoding.UTF8.GetString(bytes) == """{"t":"ping"}""")
                    {
                        continue;
                    }

                    _messages.Writer.TryWrite((result.MessageType, bytes));
                }
            }
            catch (Exception)
            {
                // Verbindung zu: Ende.
            }
            finally
            {
                _messages.Writer.TryComplete();
            }
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Bedingung nicht erreicht.");
            }

            await Task.Delay(20);
        }
    }

    private sealed class RecordingSink : IInputSink
    {
        public ConcurrentQueue<InputEvent> Events { get; } = new();

        public int ReleaseAllCalls;

        public void Handle(InputEvent input) => Events.Enqueue(input);

        public void ReleaseAll() => Interlocked.Increment(ref ReleaseAllCalls);
    }

    /// <summary>Ersetzt den JPEG-Kodierer: JPEG-Kopf, dann Breite, Höhe, Qualität und der erste Bildwert.</summary>
    private sealed class FakeEncoder : IFrameEncoder
    {
        private readonly byte[] _buffer = new byte[256];

        public ReadOnlyMemory<byte> Encode(ScreenFrame frame, int quality, double scale)
        {
            Array.Clear(_buffer);
            _buffer[0] = 0xFF;
            _buffer[1] = 0xD8;
            _buffer[2] = (byte)frame.Width;
            _buffer[3] = (byte)frame.Height;
            _buffer[4] = (byte)quality;
            _buffer[5] = Marshal.ReadByte(frame.Data);
            return _buffer;
        }

        public void Dispose()
        {
        }
    }

    /// <summary>Ein kleiner künstlicher Bildschirm, dessen Inhalt der Test gezielt ändern kann.</summary>
    private sealed class FakeScreen : IScreenSource
    {
        private const int Width = 64;
        private const int Height = 48;
        private readonly State _state;
        private readonly IntPtr _buffer = Marshal.AllocHGlobal(Width * Height * 4);
        private int _delivered = -1;

        public FakeScreen(State state)
        {
            _state = state;
        }

        public bool TryCapture(bool force, out ScreenFrame frame)
        {
            Interlocked.Increment(ref _state.Captures);
            var version = Volatile.Read(ref _state.Version);
            if (!force && version == _delivered)
            {
                frame = default;
                return false;
            }

            _delivered = version;
            var pixels = new byte[Width * Height * 4];
            Array.Fill(pixels, (byte)(40 + (version * 50)));
            Marshal.Copy(pixels, 0, _buffer, pixels.Length);
            frame = new ScreenFrame(_buffer, Width, Height, Width * 4);
            return true;
        }

        public void Dispose() => Marshal.FreeHGlobal(_buffer);

        public sealed class State
        {
            public int Version;
            public int Captures;

            public void Change() => Interlocked.Increment(ref Version);
        }
    }
}
