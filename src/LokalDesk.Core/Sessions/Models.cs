namespace LokalDesk.Core.Sessions;

public enum InvitationState
{
    /// <summary>Link und PIN können benutzt werden.</summary>
    Open,

    /// <summary>Die PIN wurde richtig eingegeben und ist damit verbraucht.</summary>
    PinUsed,

    /// <summary>Link und PIN sind wertlos.</summary>
    Invalid,
}

public enum InvalidReason
{
    None,
    Expired,
    TooManyAttempts,
    Denied,
    RequestCancelled,
    SessionEnded,
    Replaced,
    Shutdown,
}

public enum EndReason
{
    HostEnded,
    Hotkey,
    RemoteDisconnected,
    Replaced,
    AppClosing,

    /// <summary>Der PC wurde gesperrt oder der Benutzer gewechselt: Es ist niemand mehr davor.</summary>
    PcLocked,
}

/// <summary>Eine Einladung: ein Link-Code und eine PIN, die zusammen genau einmal gelten.</summary>
public sealed class Invitation
{
    internal Invitation(string token, string pin, DateTimeOffset createdAt, DateTimeOffset expiresAt)
    {
        Token = token;
        Pin = pin;
        CreatedAt = createdAt;
        ExpiresAt = expiresAt;
    }

    public string Token { get; }
    public string Pin { get; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset ExpiresAt { get; }
    public int FailedAttempts { get; internal set; }
    public InvitationState State { get; internal set; } = InvitationState.Open;
    public InvalidReason InvalidReason { get; internal set; } = InvalidReason.None;
}

/// <summary>Eine Zugriffsanfrage, die auf die Bestätigung am PC wartet.</summary>
public sealed class JoinRequest
{
    private readonly TaskCompletionSource<ActiveSession?> _decision =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal JoinRequest(string name, string remoteAddress, DateTimeOffset requestedAt)
    {
        Name = name;
        RemoteAddress = remoteAddress;
        RequestedAt = requestedAt;
    }

    public Guid Id { get; } = Guid.NewGuid();
    public string Name { get; }
    public string RemoteAddress { get; }
    public DateTimeOffset RequestedAt { get; }

    /// <summary>Liefert die Sitzung nach «Erlauben», sonst null (abgelehnt oder zurückgezogen).</summary>
    public Task<ActiveSession?> Decision => _decision.Task;

    internal void Complete(ActiveSession? session) => _decision.TrySetResult(session);
}

/// <summary>Die laufende Sitzung. Es gibt höchstens eine.</summary>
public sealed class ActiveSession
{
    private readonly CancellationTokenSource _ended = new();

    internal ActiveSession(string name, string remoteAddress, DateTimeOffset startedAt)
    {
        Name = name;
        RemoteAddress = remoteAddress;
        StartedAt = startedAt;
    }

    public Guid Id { get; } = Guid.NewGuid();
    public string Name { get; }
    public string RemoteAddress { get; }
    public DateTimeOffset StartedAt { get; }

    /// <summary>Wird ausgelöst, sobald die Sitzung endet. Übertragung und Eingaben hängen daran.</summary>
    public CancellationToken Ended => _ended.Token;

    public EndReason? EndReason { get; private set; }

    internal void MarkEnded(EndReason reason) => EndReason = reason;

    internal void Cancel()
    {
        try
        {
            _ended.Cancel();
        }
        catch (AggregateException)
        {
            // Ein Abbruch-Handler ist fehlgeschlagen. Die Sitzung gilt trotzdem als beendet.
        }
    }
}

public enum JoinStatus
{
    Accepted,
    InvalidLink,
    WrongPin,
    InvalidName,
}

public readonly record struct JoinResult(JoinStatus Status, int AttemptsLeft, JoinRequest? Request);

public sealed record AuditEntry(DateTimeOffset Time, string Message);
