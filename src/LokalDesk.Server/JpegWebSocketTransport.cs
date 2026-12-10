using System.Diagnostics;
using LokalDesk.Core.Input;
using LokalDesk.Core.Protocol;
using LokalDesk.Core.Transport;

namespace LokalDesk.Server;

/// <summary>
/// Der Transport der ersten Version: jedes Bild als JPEG in einer binären WebSocket-Nachricht.
/// Der Browser bestätigt jedes Bild. Erst danach wird das nächste aufgenommen und gesendet,
/// es staut sich also nie etwas.
/// </summary>
internal sealed class JpegWebSocketTransport : IRemoteTransport, IDisposable
{
    private static readonly TimeSpan PingInterval = TimeSpan.FromSeconds(5);
    private const long SilenceLimitMs = 20_000;

    private readonly WsConnection _connection;
    private readonly IFrameEncoder _encoder;
    private readonly AdaptiveQuality _quality = new();
    private volatile TaskCompletionSource _ready = Completed();
    private long _sentAt;
    private double _encodeMs;

    public JpegWebSocketTransport(WsConnection connection, IFrameEncoder encoder)
    {
        _connection = connection;
        _encoder = encoder;
    }

    public event Action<InputEvent>? InputReceived;

    public Task WaitUntilReadyForFrameAsync(CancellationToken cancellationToken) =>
        _ready.Task.WaitAsync(cancellationToken);

    public async Task SendFrameAsync(ScreenFrame frame, CancellationToken cancellationToken)
    {
        _quality.SetSourceSize(frame.Width);

        var started = Stopwatch.GetTimestamp();
        var jpeg = _encoder.Encode(frame, _quality.Quality, _quality.Scale);
        _encodeMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;

        _ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Interlocked.Exchange(ref _sentAt, Stopwatch.GetTimestamp());
        await _connection.SendBinaryAsync(jpeg, cancellationToken).ConfigureAwait(false);
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var heartbeatStop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var heartbeat = HeartbeatAsync(heartbeatStop.Token);
        try
        {
            await foreach (var message in _connection.Incoming.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                switch (message.Type)
                {
                    case ClientMessageType.Ack:
                        var ready = _ready;
                        if (!ready.Task.IsCompleted)
                        {
                            var sentAt = Interlocked.Read(ref _sentAt);
                            _quality.Report(_encodeMs, Stopwatch.GetElapsedTime(sentAt).TotalMilliseconds);
                            ready.TrySetResult();
                        }

                        break;
                    case ClientMessageType.Input:
                        InputReceived?.Invoke(message.Input);
                        break;
                    case ClientMessageType.Bye:
                        return;
                }
            }
        }
        finally
        {
            heartbeatStop.Cancel();
            try
            {
                await heartbeat.ConfigureAwait(false);
            }
            catch (Exception ex) when (WsConnection.IsConnectionEnd(ex))
            {
            }
        }
    }

    public void Dispose() => _encoder.Dispose();

    /// <summary>
    /// Fragt regelmässig nach, ob der Browser noch da ist. Kommt 20 Sekunden lang nichts zurück,
    /// wird die Verbindung gekappt. Damit endet die Sitzung auch dann, wenn das WLAN wegbricht.
    /// </summary>
    private async Task HeartbeatAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(PingInterval, cancellationToken).ConfigureAwait(false);
            if (_connection.SilenceMs > SilenceLimitMs)
            {
                _connection.Abort();
                return;
            }

            await _connection.SendTextAsync(ServerMessages.Ping, cancellationToken).ConfigureAwait(false);
        }
    }

    private static TaskCompletionSource Completed()
    {
        var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.SetResult();
        return source;
    }
}
