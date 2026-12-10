using System.Text.Json;
using LokalDesk.Core.Input;

namespace LokalDesk.Core.Protocol;

public enum ClientMessageType
{
    Hello,
    Ack,
    Pong,
    Bye,
    Input,
}

/// <summary>Eine Nachricht aus dem Browser (JSON-Text über den WebSocket).</summary>
public readonly record struct ClientMessage(
    ClientMessageType Type,
    string? Name = null,
    string? Pin = null,
    InputEvent Input = default)
{
    public const int MaxBytes = 2048;
    private const int MaxCodeLength = 32;
    private const int MaxWheel = 12_000;

    /// <summary>
    /// Liest eine Nachricht. Alles Unbekannte oder Unplausible wird verworfen, Zahlen werden
    /// auf ihren gültigen Bereich begrenzt. Der Inhalt stammt von einem fremden Gerät.
    /// </summary>
    public static bool TryParse(ReadOnlySpan<byte> utf8, out ClientMessage message)
    {
        message = default;
        if (utf8.Length == 0 || utf8.Length > MaxBytes)
        {
            return false;
        }

        try
        {
            var reader = new Utf8JsonReader(utf8, new JsonReaderOptions { MaxDepth = 4 });
            using var document = JsonDocument.ParseValue(ref reader);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("t", out var typeElement) ||
                typeElement.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            switch (typeElement.GetString())
            {
                case "hello":
                    message = new ClientMessage(ClientMessageType.Hello, Text(root, "name", 200), Text(root, "pin", 16));
                    return true;
                case "ack":
                    message = new ClientMessage(ClientMessageType.Ack);
                    return true;
                case "pong":
                    message = new ClientMessage(ClientMessageType.Pong);
                    return true;
                case "bye":
                    message = new ClientMessage(ClientMessageType.Bye);
                    return true;
                case "mm":
                    return Position(root, InputKind.MouseMove, withButton: false, out message);
                case "md":
                    return Position(root, InputKind.MouseDown, withButton: true, out message);
                case "mu":
                    return Position(root, InputKind.MouseUp, withButton: true, out message);
                case "mw":
                    if (!Coordinate(root, "x", out var wx) || !Coordinate(root, "y", out var wy))
                    {
                        return false;
                    }

                    message = Wrap(new InputEvent(InputKind.Wheel, wx, wy,
                        DeltaX: Whole(root, "dx", MaxWheel), DeltaY: Whole(root, "dy", MaxWheel)));
                    return true;
                case "kd":
                    return Key(root, InputKind.KeyDown, out message);
                case "ku":
                    return Key(root, InputKind.KeyUp, out message);
                case "ra":
                    message = Wrap(new InputEvent(InputKind.ReleaseAll));
                    return true;
                default:
                    return false;
            }
        }
        catch (JsonException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static ClientMessage Wrap(InputEvent input) => new(ClientMessageType.Input, Input: input);

    private static bool Position(JsonElement root, InputKind kind, bool withButton, out ClientMessage message)
    {
        message = default;
        if (!Coordinate(root, "x", out var x) || !Coordinate(root, "y", out var y))
        {
            return false;
        }

        var button = 0;
        if (withButton)
        {
            button = Whole(root, "b", 16);
            if (button is < 0 or > 4)
            {
                return false;
            }
        }

        message = Wrap(new InputEvent(kind, x, y, button));
        return true;
    }

    private static bool Key(JsonElement root, InputKind kind, out ClientMessage message)
    {
        message = default;
        var code = Text(root, "c", MaxCodeLength);
        if (string.IsNullOrEmpty(code))
        {
            return false;
        }

        message = Wrap(new InputEvent(kind, Code: code));
        return true;
    }

    private static bool Coordinate(JsonElement root, string name, out double value)
    {
        value = 0;
        if (!root.TryGetProperty(name, out var element) ||
            element.ValueKind != JsonValueKind.Number ||
            !element.TryGetDouble(out var number) ||
            !double.IsFinite(number))
        {
            return false;
        }

        value = Math.Clamp(number, 0d, 1d);
        return true;
    }

    private static int Whole(JsonElement root, string name, int limit)
    {
        if (!root.TryGetProperty(name, out var element) ||
            element.ValueKind != JsonValueKind.Number ||
            !element.TryGetDouble(out var number) ||
            !double.IsFinite(number))
        {
            return 0;
        }

        return (int)Math.Clamp(Math.Round(number), -limit, limit);
    }

    private static string? Text(JsonElement root, string name, int maxLength)
    {
        if (!root.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var text = element.GetString();
        return text is null || text.Length > maxLength ? null : text;
    }
}

/// <summary>Die Nachrichten vom PC an den Browser.</summary>
public static class ServerMessages
{
    public const string Waiting = """{"t":"waiting"}""";
    public const string Invalid = """{"t":"invalid"}""";
    public const string InvalidName = """{"t":"name"}""";
    public const string Denied = """{"t":"denied"}""";
    public const string Start = """{"t":"start"}""";
    public const string Ping = """{"t":"ping"}""";

    public static string WrongPin(int attemptsLeft) => $$"""{"t":"pin_wrong","left":{{attemptsLeft}}}""";

    public static string End(string reason) => $$"""{"t":"end","r":"{{reason}}"}""";
}
