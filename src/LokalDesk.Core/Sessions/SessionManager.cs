using LokalDesk.Core.Security;

namespace LokalDesk.Core.Sessions;

/// <summary>
/// Hält den gesamten Sicherheitszustand: die aktuelle Einladung (Link + PIN), eine wartende
/// Anfrage und die laufende Sitzung. Alle Regeln stehen hier und nirgends sonst:
/// PIN gilt einmal und 5 Minuten, 5 Fehlversuche sperren den Link, ohne Bestätigung am PC
/// gibt es keine Sitzung, und es gibt nie mehr als eine.
/// </summary>
public sealed class SessionManager
{
    public static readonly TimeSpan PinLifetime = TimeSpan.FromMinutes(5);
    public const int MaxFailedAttempts = 5;

    private readonly object _gate = new();
    private readonly TimeProvider _time;
    private Invitation? _invitation;
    private JoinRequest? _pending;
    private ActiveSession? _session;

    public SessionManager(TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
    }

    public AuditLog Log { get; } = new();

    /// <summary>Irgendetwas am Zustand hat sich geändert (für die Anzeige).</summary>
    public event Action? Changed;

    /// <summary>Die PIN war richtig. Jetzt muss am PC erlaubt oder abgelehnt werden.</summary>
    public event Action<JoinRequest>? ApprovalRequested;

    /// <summary>Die Anfrage ist erledigt (erlaubt, abgelehnt oder zurückgezogen).</summary>
    public event Action<JoinRequest>? RequestClosed;

    public event Action<ActiveSession>? SessionStarted;
    public event Action<ActiveSession, EndReason>? SessionEnded;

    /// <summary>Link und PIN dieser Einladung sind ab jetzt wertlos.</summary>
    public event Action<Invitation>? InvitationInvalidated;

    public Invitation? Invitation
    {
        get
        {
            lock (_gate)
            {
                return _invitation;
            }
        }
    }

    public JoinRequest? Pending
    {
        get
        {
            lock (_gate)
            {
                return _pending;
            }
        }
    }

    public ActiveSession? Session
    {
        get
        {
            lock (_gate)
            {
                return _session;
            }
        }
    }

    /// <summary>
    /// Erzeugt einen neuen Link mit neuer PIN. Eine wartende Anfrage und eine laufende Sitzung
    /// werden dabei beendet, der alte Link ist sofort wertlos.
    /// </summary>
    public Invitation CreateInvitation()
    {
        var after = new List<Action>();
        Invitation invitation;
        lock (_gate)
        {
            CloseEverything(InvalidReason.Replaced, EndReason.Replaced, after);
            var now = _time.GetUtcNow();
            invitation = new Invitation(Secrets.NewToken(), Secrets.NewPin(), now, now + PinLifetime);
            _invitation = invitation;
            AddLog(after, now, "Neuer Link erzeugt. Die PIN gilt 5 Minuten.");
            after.Add(() => Changed?.Invoke());
        }

        Run(after);
        return invitation;
    }

    /// <summary>Prüft, ob der Link-Code zur aktuellen, noch offenen Einladung gehört.</summary>
    public bool IsLinkOpen(string? token)
    {
        var after = new List<Action>();
        bool open;
        lock (_gate)
        {
            open = IsOpenCore(token, after);
        }

        Run(after);
        return open;
    }

    /// <summary>
    /// Nimmt Name und PIN aus dem Browser entgegen. Bei richtiger PIN ist sie verbraucht und
    /// es entsteht eine Anfrage, die am PC bestätigt werden muss.
    /// </summary>
    public JoinResult SubmitPin(string? token, string? name, string? pin, string remoteAddress)
    {
        var after = new List<Action>();
        JoinResult result;
        lock (_gate)
        {
            result = SubmitPinCore(token, name, pin, remoteAddress, after);
        }

        Run(after);
        return result;
    }

    /// <summary>«Erlauben» am PC. Erst dieser Aufruf erzeugt eine Sitzung.</summary>
    public ActiveSession? Approve(Guid requestId)
    {
        var after = new List<Action>();
        ActiveSession? session = null;
        lock (_gate)
        {
            var request = _pending;
            if (request is null || request.Id != requestId || _session is not null)
            {
                return null;
            }

            var now = _time.GetUtcNow();
            session = new ActiveSession(request.Name, request.RemoteAddress, now);
            _pending = null;
            _session = session;
            AddLog(after, now, $"Zugriff erlaubt: {request.Name} ({request.RemoteAddress}) ist verbunden.");
            var started = session;
            after.Add(() => SessionStarted?.Invoke(started));
            after.Add(() => request.Complete(started));
            after.Add(() => RequestClosed?.Invoke(request));
            after.Add(() => Changed?.Invoke());
        }

        Run(after);
        return session;
    }

    /// <summary>«Ablehnen» am PC. Der Link ist danach wertlos.</summary>
    public bool Deny(Guid requestId) =>
        ClosePending(requestId, InvalidReason.Denied, r => $"Zugriff abgelehnt: {r.Name} ({r.RemoteAddress}).");

    /// <summary>Die andere Person hat den Browser geschlossen, bevor entschieden wurde.</summary>
    public bool CancelRequest(Guid requestId) =>
        ClosePending(requestId, InvalidReason.RequestCancelled,
            r => $"Anfrage zurückgezogen: {r.Name} ({r.RemoteAddress}) hat die Verbindung getrennt.");

    /// <summary>Beendet die laufende Sitzung, egal welche.</summary>
    public bool EndSession(EndReason reason)
    {
        var after = new List<Action>();
        bool ended;
        lock (_gate)
        {
            ended = EndSessionCore(reason, after);
        }

        Run(after);
        return ended;
    }

    /// <summary>Beendet die Sitzung nur, wenn es noch genau diese ist.</summary>
    public bool EndSession(Guid sessionId, EndReason reason)
    {
        var after = new List<Action>();
        bool ended;
        lock (_gate)
        {
            ended = _session is not null && _session.Id == sessionId && EndSessionCore(reason, after);
        }

        Run(after);
        return ended;
    }

    /// <summary>Lässt die PIN ablaufen, wenn ihre 5 Minuten um sind. Die App ruft das regelmässig auf.</summary>
    public void Tick()
    {
        var after = new List<Action>();
        lock (_gate)
        {
            ExpireIfDue(after);
        }

        Run(after);
    }

    /// <summary>Anderes Netzwerk gewählt: alles beenden und entwerten, ohne neuen Link.</summary>
    public void Reset()
    {
        var after = new List<Action>();
        lock (_gate)
        {
            CloseEverything(InvalidReason.Replaced, EndReason.Replaced, after);
            after.Add(() => Changed?.Invoke());
        }

        Run(after);
    }

    /// <summary>App wird geschlossen: alles beenden, alles entwerten.</summary>
    public void Shutdown()
    {
        var after = new List<Action>();
        lock (_gate)
        {
            CloseEverything(InvalidReason.Shutdown, EndReason.AppClosing, after);
            after.Add(() => Changed?.Invoke());
        }

        Run(after);
    }

    private JoinResult SubmitPinCore(string? token, string? name, string? pin, string remoteAddress, List<Action> after)
    {
        if (!IsOpenCore(token, after))
        {
            return new JoinResult(JoinStatus.InvalidLink, 0, null);
        }

        var invitation = _invitation!;
        var attemptsLeft = MaxFailedAttempts - invitation.FailedAttempts;
        if (!NameRules.TryNormalize(name, out var cleanName))
        {
            return new JoinResult(JoinStatus.InvalidName, attemptsLeft, null);
        }

        var now = _time.GetUtcNow();
        if (!Secrets.FixedTimeEquals(pin, invitation.Pin))
        {
            invitation.FailedAttempts++;
            attemptsLeft = MaxFailedAttempts - invitation.FailedAttempts;
            AddLog(after, now,
                $"Falsche PIN von {remoteAddress} (Versuch {invitation.FailedAttempts} von {MaxFailedAttempts}).");
            if (attemptsLeft <= 0)
            {
                AddLog(after, now, "Link gesperrt: zu viele falsche PIN-Eingaben. Erzeuge einen neuen Link.");
                Invalidate(InvalidReason.TooManyAttempts, after);
            }

            after.Add(() => Changed?.Invoke());
            return new JoinResult(JoinStatus.WrongPin, Math.Max(attemptsLeft, 0), null);
        }

        // Richtige PIN: Sie ist ab jetzt verbraucht, egal wie am PC entschieden wird.
        invitation.State = InvitationState.PinUsed;
        var request = new JoinRequest(cleanName, remoteAddress, now);
        _pending = request;
        AddLog(after, now, $"{cleanName} ({remoteAddress}) möchte zugreifen.");
        after.Add(() => ApprovalRequested?.Invoke(request));
        after.Add(() => Changed?.Invoke());
        return new JoinResult(JoinStatus.Accepted, attemptsLeft, request);
    }

    private bool IsOpenCore(string? token, List<Action> after)
    {
        ExpireIfDue(after);
        var invitation = _invitation;
        if (invitation is null || invitation.State != InvitationState.Open)
        {
            return false;
        }

        return Secrets.FixedTimeEquals(token, invitation.Token);
    }

    private void ExpireIfDue(List<Action> after)
    {
        var invitation = _invitation;
        if (invitation is null || invitation.State != InvitationState.Open)
        {
            return;
        }

        var now = _time.GetUtcNow();
        if (now < invitation.ExpiresAt)
        {
            return;
        }

        AddLog(after, now, "PIN abgelaufen. Der Link ist ungültig.");
        Invalidate(InvalidReason.Expired, after);
        after.Add(() => Changed?.Invoke());
    }

    private bool ClosePending(Guid requestId, InvalidReason reason, Func<JoinRequest, string> logText)
    {
        var after = new List<Action>();
        lock (_gate)
        {
            var request = _pending;
            if (request is null || request.Id != requestId)
            {
                return false;
            }

            _pending = null;
            AddLog(after, _time.GetUtcNow(), logText(request));
            Invalidate(reason, after);
            after.Add(() => request.Complete(null));
            after.Add(() => RequestClosed?.Invoke(request));
            after.Add(() => Changed?.Invoke());
        }

        Run(after);
        return true;
    }

    private bool EndSessionCore(EndReason reason, List<Action> after)
    {
        var session = _session;
        if (session is null)
        {
            return false;
        }

        _session = null;
        session.MarkEnded(reason);
        var now = _time.GetUtcNow();
        var duration = now - session.StartedAt;

        // Zuerst wird abgeschaltet (Übertragung und Eingaben), erst danach protokolliert und angezeigt.
        after.Add(session.Cancel);
        after.Add(() => SessionEnded?.Invoke(session, reason));
        AddLog(after, now,
            $"Getrennt: {session.Name} ({session.RemoteAddress}) nach {FormatDuration(duration)}. {Describe(reason)}");
        Invalidate(InvalidReason.SessionEnded, after);
        after.Add(() => Changed?.Invoke());
        return true;
    }

    private void CloseEverything(InvalidReason invalidReason, EndReason endReason, List<Action> after)
    {
        var request = _pending;
        if (request is not null)
        {
            _pending = null;
            AddLog(after, _time.GetUtcNow(), $"Anfrage verworfen: {request.Name} ({request.RemoteAddress}).");
            after.Add(() => request.Complete(null));
            after.Add(() => RequestClosed?.Invoke(request));
        }

        EndSessionCore(endReason, after);
        Invalidate(invalidReason, after);
    }

    private void Invalidate(InvalidReason reason, List<Action> after)
    {
        var invitation = _invitation;
        if (invitation is null || invitation.State == InvitationState.Invalid)
        {
            return;
        }

        invitation.State = InvitationState.Invalid;
        invitation.InvalidReason = reason;
        after.Add(() => InvitationInvalidated?.Invoke(invitation));
    }

    /// <summary>Hält etwas im Protokoll fest, das nicht aus der Sitzungsverwaltung selbst kommt.</summary>
    public void Note(string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        Log.Add(new AuditEntry(_time.GetUtcNow(), message));
    }

    private void AddLog(List<Action> after, DateTimeOffset time, string message)
    {
        var entry = new AuditEntry(time, message);
        after.Add(() => Log.Add(entry));
    }

    /// <summary>Ereignisse laufen ausserhalb der Sperre, damit Abonnenten nichts blockieren können.</summary>
    private static void Run(List<Action> after)
    {
        foreach (var action in after)
        {
            action();
        }
    }

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero)
        {
            duration = TimeSpan.Zero;
        }

        return duration.TotalHours >= 1
            ? $"{(int)duration.TotalHours} h {duration.Minutes} min"
            : $"{duration.Minutes} min {duration.Seconds} s";
    }

    private static string Describe(EndReason reason) => reason switch
    {
        EndReason.HostEnded => "Am PC beendet.",
        EndReason.Hotkey => "Am PC mit dem Hotkey beendet.",
        EndReason.RemoteDisconnected => "Die andere Seite hat getrennt.",
        EndReason.Replaced => "Neuer Link oder anderes Netzwerk gewählt.",
        EndReason.AppClosing => "LokalDesk wurde geschlossen.",
        EndReason.PcLocked => "Der PC wurde gesperrt.",
        _ => string.Empty,
    };
}
