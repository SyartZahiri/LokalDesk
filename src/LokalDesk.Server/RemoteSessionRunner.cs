using System.Diagnostics;
using LokalDesk.Core.Input;
using LokalDesk.Core.Transport;

namespace LokalDesk.Server;

/// <summary>
/// Verbindet für die Dauer einer Sitzung Bildquelle, Transport und Eingabe. Kennt weder
/// WebSockets noch JPEG, sondern nur die Schnittstellen.
/// </summary>
internal sealed class RemoteSessionRunner
{
    /// <summary>Höchstens 30 Bilder pro Sekunde.</summary>
    private const int MinFrameIntervalMs = 33;

    /// <summary>Wartezeit, wenn sich am Bildschirm nichts geändert hat.</summary>
    private const int IdlePollMs = 15;

    private readonly Func<IScreenSource> _screenFactory;
    private readonly IInputSink _input;

    public RemoteSessionRunner(Func<IScreenSource> screenFactory, IInputSink input)
    {
        _screenFactory = screenFactory;
        _input = input;
    }

    /// <summary>Läuft, bis die Sitzung beendet wird oder die Gegenseite weg ist.</summary>
    public async Task RunAsync(IRemoteTransport transport, CancellationToken sessionEnded)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(sessionEnded);
        void OnInput(InputEvent input) => _input.Handle(input);
        transport.InputReceived += OnInput;
        try
        {
            var receiving = transport.RunAsync(stop.Token);
            var sending = Task.Run(() => SendFramesAsync(transport, stop.Token), CancellationToken.None);
            await Task.WhenAny(receiving, sending).ConfigureAwait(false);
            stop.Cancel();
            await Swallow(receiving).ConfigureAwait(false);
            await Swallow(sending).ConfigureAwait(false);
        }
        finally
        {
            transport.InputReceived -= OnInput;
            _input.ReleaseAll();
        }
    }

    private async Task SendFramesAsync(IRemoteTransport transport, CancellationToken cancellationToken)
    {
        using var screen = _screenFactory();
        var clock = Stopwatch.StartNew();
        long lastSent = -MinFrameIntervalMs;
        var first = true;

        while (!cancellationToken.IsCancellationRequested)
        {
            // Erst wenn der Browser das letzte Bild bestätigt hat, wird überhaupt neu aufgenommen.
            await transport.WaitUntilReadyForFrameAsync(cancellationToken).ConfigureAwait(false);

            var wait = MinFrameIntervalMs - (clock.ElapsedMilliseconds - lastSent);
            if (wait > 0)
            {
                await Task.Delay((int)wait, cancellationToken).ConfigureAwait(false);
            }

            if (screen.TryCapture(first, out var frame))
            {
                first = false;
                lastSent = clock.ElapsedMilliseconds;
                await transport.SendFrameAsync(frame, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await Task.Delay(IdlePollMs, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static async Task Swallow(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception ex) when (WsConnection.IsConnectionEnd(ex))
        {
        }
    }
}
