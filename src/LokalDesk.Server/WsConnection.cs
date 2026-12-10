using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;
using LokalDesk.Core.Protocol;

namespace LokalDesk.Server;

/// <summary>
/// Ein WebSocket mit einer Leseschleife, die gültige Nachrichten in eine Warteschlange legt,
/// und einer Sendesperre, weil ein WebSocket nur eine Sendung gleichzeitig verträgt.
/// </summary>
internal sealed class WsConnection
{
    private readonly WebSocket _socket;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly Channel<ClientMessage> _incoming = Channel.CreateBounded<ClientMessage>(
        new BoundedChannelOptions(256) { SingleWriter = true, FullMode = BoundedChannelFullMode.Wait });

    /// <summary>Länger darf eine einzelne Sendung nicht stocken, sonst gilt die Gegenseite als weg.</summary>
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan CloseWait = TimeSpan.FromSeconds(2);

    private long _lastReceive = Environment.TickCount64;
    private Task _pump = Task.CompletedTask;

    public WsConnection(WebSocket socket)
    {
        _socket = socket;
    }

    public ChannelReader<ClientMessage> Incoming => _incoming.Reader;

    /// <summary>Millisekunden seit der letzten Nachricht der Gegenseite.</summary>
    public long SilenceMs => Environment.TickCount64 - Interlocked.Read(ref _lastReceive);

    /// <summary>Ist erledigt, sobald die Leseschleife beendet ist.</summary>
    public Task Completion => _pump;

    /// <summary>Startet die Leseschleife.</summary>
    public void Start(CancellationToken cancellationToken) => _pump = PumpAsync(cancellationToken);

    /// <summary>Liest, bis die Gegenseite schliesst, etwas Unzulässiges schickt oder abgebrochen wird.</summary>
    private async Task PumpAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[ClientMessage.MaxBytes];
        try
        {
            while (_socket.State == WebSocketState.Open)
            {
                var count = 0;
                WebSocketReceiveResult result;
                do
                {
                    if (count >= buffer.Length)
                    {
                        return; // Nachricht zu gross: Verbindung beenden.
                    }

                    result = await _socket.ReceiveAsync(
                        new ArraySegment<byte>(buffer, count, buffer.Length - count), cancellationToken).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        return;
                    }

                    count += result.Count;
                }
                while (!result.EndOfMessage);

                Interlocked.Exchange(ref _lastReceive, Environment.TickCount64);
                if (result.MessageType == WebSocketMessageType.Text &&
                    ClientMessage.TryParse(buffer.AsSpan(0, count), out var message))
                {
                    await _incoming.Writer.WriteAsync(message, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) when (IsConnectionEnd(ex))
        {
            // Verbindung weg oder abgebrochen: normales Ende.
        }
        finally
        {
            _incoming.Writer.TryComplete();
        }
    }

    public Task SendTextAsync(string json, CancellationToken cancellationToken) =>
        SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, cancellationToken);

    public Task SendBinaryAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken) =>
        SendAsync(data, WebSocketMessageType.Binary, cancellationToken);

    /// <summary>Sendet, ohne bei einer toten Verbindung eine Ausnahme zu werfen.</summary>
    public async Task TrySendTextAsync(string json)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await SendTextAsync(json, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsConnectionEnd(ex))
        {
        }
    }

    /// <summary>
    /// Schliesst ordentlich: Abschied senden und kurz warten, bis die Gegenseite ihn bestätigt.
    /// Ein sofortiger harter Abbruch würde die letzten Nachrichten («beendet», «abgelehnt»)
    /// verwerfen, bevor sie beim Browser ankommen. Hart abgebrochen wird nur, wenn die
    /// Gegenseite nicht antwortet.
    /// </summary>
    public async Task CloseAsync()
    {
        try
        {
            if (_socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                using var timeout = new CancellationTokenSource(CloseWait);
                await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, timeout.Token).ConfigureAwait(false);
            }

            await Task.WhenAny(_pump, Task.Delay(CloseWait)).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsConnectionEnd(ex))
        {
        }

        if (!_pump.IsCompleted)
        {
            Abort();
        }
    }

    public void Abort()
    {
        try
        {
            _socket.Abort();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    internal static bool IsConnectionEnd(Exception ex) =>
        ex is OperationCanceledException or WebSocketException or IOException
            or ObjectDisposedException or InvalidOperationException or ChannelClosedException;

    private async Task SendAsync(ReadOnlyMemory<byte> data, WebSocketMessageType type, CancellationToken cancellationToken)
    {
        await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Eine begonnene Sendung wird nicht mit der Sitzung abgebrochen: Ein Abbruch mitten
            // in der Nachricht macht den WebSocket unbrauchbar, und der Browser erführe nicht
            // mehr, warum Schluss ist. Stockt sie zu lange, gilt die Gegenseite als weg.
            using var limit = new CancellationTokenSource(SendTimeout);
            await _socket.SendAsync(data, type, endOfMessage: true, limit.Token).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }
}
