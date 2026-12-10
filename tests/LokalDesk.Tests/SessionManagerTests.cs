using LokalDesk.Core.Sessions;
using Xunit;

namespace LokalDesk.Tests;

/// <summary>Eine Uhr, die nur läuft, wenn der Test sie stellt.</summary>
internal sealed class TestClock : TimeProvider
{
    private DateTimeOffset _now = new(2026, 1, 15, 10, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

public class SessionManagerTests
{
    private const string Ip = "192.168.1.40";
    private readonly TestClock _clock = new();
    private readonly SessionManager _manager;

    public SessionManagerTests()
    {
        _manager = new SessionManager(_clock);
    }

    private static string WrongPin(string pin) => pin == "000000" ? "000001" : "000000";

    private (Invitation Invitation, JoinRequest Request) JoinWithCorrectPin(string name = "Max")
    {
        var invitation = _manager.CreateInvitation();
        var result = _manager.SubmitPin(invitation.Token, name, invitation.Pin, Ip);
        Assert.Equal(JoinStatus.Accepted, result.Status);
        return (invitation, result.Request!);
    }

    // ---------- Einladung ----------

    [Fact]
    public void OhneEinladung_IstKeinLinkGueltig()
    {
        Assert.False(_manager.IsLinkOpen("irgendwas"));
        Assert.Equal(JoinStatus.InvalidLink, _manager.SubmitPin("irgendwas", "Max", "123456", Ip).Status);
    }

    [Fact]
    public void NeueEinladung_IstOffenUndGiltFuenfMinuten()
    {
        var invitation = _manager.CreateInvitation();

        Assert.Equal(InvitationState.Open, invitation.State);
        Assert.Equal(TimeSpan.FromMinutes(5), invitation.ExpiresAt - invitation.CreatedAt);
        Assert.True(_manager.IsLinkOpen(invitation.Token));
    }

    [Fact]
    public void FalscherLinkCode_WirdAbgewiesen_OhneFehlversuchZuZaehlen()
    {
        var invitation = _manager.CreateInvitation();

        var result = _manager.SubmitPin(invitation.Token + "x", "Max", invitation.Pin, Ip);

        Assert.Equal(JoinStatus.InvalidLink, result.Status);
        Assert.Equal(0, invitation.FailedAttempts);
        Assert.Null(_manager.Pending);
    }

    [Fact]
    public void NeueEinladung_MachtDieAlteWertlos()
    {
        var first = _manager.CreateInvitation();
        var second = _manager.CreateInvitation();

        Assert.NotEqual(first.Token, second.Token);
        Assert.Equal(InvitationState.Invalid, first.State);
        Assert.Equal(InvalidReason.Replaced, first.InvalidReason);
        Assert.False(_manager.IsLinkOpen(first.Token));
        Assert.Equal(JoinStatus.InvalidLink, _manager.SubmitPin(first.Token, "Max", first.Pin, Ip).Status);
        Assert.True(_manager.IsLinkOpen(second.Token));
    }

    // ---------- PIN ----------

    [Fact]
    public void RichtigePin_ErzeugtAnfrage_AberNochKeineSitzung()
    {
        JoinRequest? announced = null;
        _manager.ApprovalRequested += r => announced = r;

        var (_, request) = JoinWithCorrectPin();

        Assert.Same(request, announced);
        Assert.Same(request, _manager.Pending);
        Assert.Equal("Max", request.Name);
        Assert.Equal(Ip, request.RemoteAddress);
        Assert.Null(_manager.Session);
        Assert.False(request.Decision.IsCompleted);
    }

    [Fact]
    public void Pin_GiltNurEinmal()
    {
        var (invitation, _) = JoinWithCorrectPin();

        var second = _manager.SubmitPin(invitation.Token, "Eva", invitation.Pin, "192.168.1.41");

        Assert.Equal(InvitationState.PinUsed, invitation.State);
        Assert.Equal(JoinStatus.InvalidLink, second.Status);
        Assert.False(_manager.IsLinkOpen(invitation.Token));
        Assert.Equal("Max", _manager.Pending!.Name);
    }

    [Fact]
    public void FalschePin_ZaehltFehlversuch_UndNenntVerbleibende()
    {
        var invitation = _manager.CreateInvitation();

        var result = _manager.SubmitPin(invitation.Token, "Max", WrongPin(invitation.Pin), Ip);

        Assert.Equal(JoinStatus.WrongPin, result.Status);
        Assert.Equal(4, result.AttemptsLeft);
        Assert.Equal(1, invitation.FailedAttempts);
        Assert.Null(_manager.Pending);
        Assert.True(_manager.IsLinkOpen(invitation.Token));
    }

    [Fact]
    public void NachVierFehlversuchen_FunktioniertDieRichtigePinNoch()
    {
        var invitation = _manager.CreateInvitation();
        for (var i = 0; i < 4; i++)
        {
            _manager.SubmitPin(invitation.Token, "Max", WrongPin(invitation.Pin), Ip);
        }

        Assert.Equal(JoinStatus.Accepted, _manager.SubmitPin(invitation.Token, "Max", invitation.Pin, Ip).Status);
    }

    [Fact]
    public void NachFuenfFehlversuchen_IstDerLinkGesperrt_AuchFuerDieRichtigePin()
    {
        var invitation = _manager.CreateInvitation();
        Invitation? invalidated = null;
        _manager.InvitationInvalidated += i => invalidated = i;

        JoinResult last = default;
        for (var i = 0; i < SessionManager.MaxFailedAttempts; i++)
        {
            last = _manager.SubmitPin(invitation.Token, "Max", WrongPin(invitation.Pin), Ip);
        }

        Assert.Equal(JoinStatus.WrongPin, last.Status);
        Assert.Equal(0, last.AttemptsLeft);
        Assert.Equal(InvitationState.Invalid, invitation.State);
        Assert.Equal(InvalidReason.TooManyAttempts, invitation.InvalidReason);
        Assert.Same(invitation, invalidated);
        Assert.False(_manager.IsLinkOpen(invitation.Token));
        Assert.Equal(JoinStatus.InvalidLink, _manager.SubmitPin(invitation.Token, "Max", invitation.Pin, Ip).Status);
        Assert.Null(_manager.Pending);
    }

    [Fact]
    public void Fehlversuche_ZaehlenUeberAlleAbsenderHinweg()
    {
        var invitation = _manager.CreateInvitation();
        for (var i = 0; i < SessionManager.MaxFailedAttempts; i++)
        {
            _manager.SubmitPin(invitation.Token, "Max", WrongPin(invitation.Pin), $"192.168.1.{50 + i}");
        }

        Assert.Equal(InvitationState.Invalid, invitation.State);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("abcdef")]
    public void UnsinnigePin_ZaehltAlsFehlversuch(string? pin)
    {
        var invitation = _manager.CreateInvitation();
        if (pin == invitation.Pin)
        {
            return;
        }

        var result = _manager.SubmitPin(invitation.Token, "Max", pin, Ip);

        Assert.Equal(JoinStatus.WrongPin, result.Status);
        Assert.Equal(1, invitation.FailedAttempts);
    }

    // ---------- Ablauf ----------

    [Fact]
    public void KurzVorAblauf_GiltDiePinNoch()
    {
        var invitation = _manager.CreateInvitation();
        _clock.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));

        Assert.True(_manager.IsLinkOpen(invitation.Token));
        Assert.Equal(JoinStatus.Accepted, _manager.SubmitPin(invitation.Token, "Max", invitation.Pin, Ip).Status);
    }

    [Fact]
    public void NachFuenfMinuten_IstDiePinAbgelaufen()
    {
        var invitation = _manager.CreateInvitation();
        _clock.Advance(TimeSpan.FromMinutes(5));

        var result = _manager.SubmitPin(invitation.Token, "Max", invitation.Pin, Ip);

        Assert.Equal(JoinStatus.InvalidLink, result.Status);
        Assert.Equal(InvitationState.Invalid, invitation.State);
        Assert.Equal(InvalidReason.Expired, invitation.InvalidReason);
        Assert.Null(_manager.Pending);
    }

    [Fact]
    public void Tick_LaesstDiePinAblaufen_UndMeldetEs()
    {
        var invitation = _manager.CreateInvitation();
        Invitation? invalidated = null;
        _manager.InvitationInvalidated += i => invalidated = i;

        _manager.Tick();
        Assert.Null(invalidated);

        _clock.Advance(TimeSpan.FromMinutes(6));
        _manager.Tick();

        Assert.Same(invitation, invalidated);
        Assert.False(_manager.IsLinkOpen(invitation.Token));
    }

    [Fact]
    public void WartendeAnfrage_LaeuftNichtAb()
    {
        var (invitation, request) = JoinWithCorrectPin();

        _clock.Advance(TimeSpan.FromMinutes(30));
        _manager.Tick();

        Assert.Equal(InvitationState.PinUsed, invitation.State);
        Assert.NotNull(_manager.Approve(request.Id));
    }

    // ---------- Bestätigung ----------

    [Fact]
    public async Task Erlauben_StartetDieSitzung()
    {
        var (_, request) = JoinWithCorrectPin();
        ActiveSession? started = null;
        _manager.SessionStarted += s => started = s;

        var session = _manager.Approve(request.Id);

        Assert.NotNull(session);
        Assert.Same(session, started);
        Assert.Same(session, _manager.Session);
        Assert.Null(_manager.Pending);
        Assert.Same(session, await request.Decision);
        Assert.Equal("Max", session!.Name);
        Assert.Equal(Ip, session.RemoteAddress);
        Assert.False(session.Ended.IsCancellationRequested);
    }

    [Fact]
    public void Erlauben_MitFalscherKennung_TutNichts()
    {
        var (_, request) = JoinWithCorrectPin();

        Assert.Null(_manager.Approve(Guid.NewGuid()));

        Assert.Null(_manager.Session);
        Assert.Same(request, _manager.Pending);
    }

    [Fact]
    public void Erlauben_GehtNurEinmal()
    {
        var (_, request) = JoinWithCorrectPin();

        Assert.NotNull(_manager.Approve(request.Id));
        Assert.Null(_manager.Approve(request.Id));
    }

    [Fact]
    public async Task Ablehnen_MachtLinkWertlos_UndEsGibtKeineSitzung()
    {
        var (invitation, request) = JoinWithCorrectPin();
        JoinRequest? closed = null;
        _manager.RequestClosed += r => closed = r;

        Assert.True(_manager.Deny(request.Id));

        Assert.Null(await request.Decision);
        Assert.Same(request, closed);
        Assert.Null(_manager.Session);
        Assert.Null(_manager.Pending);
        Assert.Equal(InvalidReason.Denied, invitation.InvalidReason);
        Assert.Equal(JoinStatus.InvalidLink, _manager.SubmitPin(invitation.Token, "Max", invitation.Pin, Ip).Status);
        Assert.Null(_manager.Approve(request.Id));
    }

    [Fact]
    public async Task ZurueckgezogeneAnfrage_KannNichtMehrErlaubtWerden()
    {
        var (invitation, request) = JoinWithCorrectPin();

        Assert.True(_manager.CancelRequest(request.Id));

        Assert.Null(await request.Decision);
        Assert.Null(_manager.Approve(request.Id));
        Assert.Null(_manager.Session);
        Assert.Equal(InvalidReason.RequestCancelled, invitation.InvalidReason);
    }

    // ---------- Sitzung ----------

    [Fact]
    public void SitzungBeenden_LoestAbbruchAus_UndEntwertetLinkUndPin()
    {
        var (invitation, request) = JoinWithCorrectPin();
        var session = _manager.Approve(request.Id)!;
        (ActiveSession Session, EndReason Reason)? ended = null;
        _manager.SessionEnded += (s, r) => ended = (s, r);

        Assert.True(_manager.EndSession(EndReason.HostEnded));

        Assert.True(session.Ended.IsCancellationRequested);
        Assert.Equal(EndReason.HostEnded, session.EndReason);
        Assert.Equal((session, EndReason.HostEnded), ended);
        Assert.Null(_manager.Session);
        Assert.Equal(InvitationState.Invalid, invitation.State);
        Assert.Equal(InvalidReason.SessionEnded, invitation.InvalidReason);
        Assert.False(_manager.IsLinkOpen(invitation.Token));
        Assert.Equal(JoinStatus.InvalidLink, _manager.SubmitPin(invitation.Token, "Max", invitation.Pin, Ip).Status);
    }

    [Fact]
    public void SitzungBeenden_WeilPcGesperrt_StehtSoImProtokoll()
    {
        var (invitation, request) = JoinWithCorrectPin();
        var session = _manager.Approve(request.Id)!;

        Assert.True(_manager.EndSession(EndReason.PcLocked));

        Assert.True(session.Ended.IsCancellationRequested);
        Assert.Equal(InvitationState.Invalid, invitation.State);
        var entry = Assert.Single(_manager.Log.Snapshot(), e => e.Message.StartsWith("Getrennt"));
        Assert.EndsWith("Der PC wurde gesperrt.", entry.Message);
    }

    [Fact]
    public void SitzungBeenden_OhneSitzung_TutNichts()
    {
        Assert.False(_manager.EndSession(EndReason.HostEnded));
    }

    [Fact]
    public void SitzungBeenden_MitFremderKennung_TutNichts()
    {
        var (_, request) = JoinWithCorrectPin();
        var session = _manager.Approve(request.Id)!;

        Assert.False(_manager.EndSession(Guid.NewGuid(), EndReason.RemoteDisconnected));
        Assert.Same(session, _manager.Session);

        Assert.True(_manager.EndSession(session.Id, EndReason.RemoteDisconnected));
        Assert.Equal(EndReason.RemoteDisconnected, session.EndReason);
    }

    [Fact]
    public void WaehrendEinerSitzung_KommtNiemandWeiteresHinein()
    {
        var (invitation, request) = JoinWithCorrectPin();
        var session = _manager.Approve(request.Id)!;

        var intruder = _manager.SubmitPin(invitation.Token, "Eva", invitation.Pin, "192.168.1.41");

        Assert.Equal(JoinStatus.InvalidLink, intruder.Status);
        Assert.Null(_manager.Pending);
        Assert.Same(session, _manager.Session);
    }

    [Fact]
    public void NeueEinladung_BeendetLaufendeSitzung()
    {
        var (_, request) = JoinWithCorrectPin();
        var session = _manager.Approve(request.Id)!;

        var next = _manager.CreateInvitation();

        Assert.True(session.Ended.IsCancellationRequested);
        Assert.Equal(EndReason.Replaced, session.EndReason);
        Assert.Null(_manager.Session);
        Assert.Equal(InvitationState.Open, next.State);
    }

    [Fact]
    public async Task NeueEinladung_VerwirftWartendeAnfrage()
    {
        var (_, request) = JoinWithCorrectPin();

        _manager.CreateInvitation();

        Assert.Null(await request.Decision);
        Assert.Null(_manager.Pending);
        Assert.Null(_manager.Approve(request.Id));
    }

    [Fact]
    public async Task Shutdown_BeendetAlles()
    {
        var (invitation, request) = JoinWithCorrectPin();
        var session = _manager.Approve(request.Id)!;

        _manager.Shutdown();

        Assert.True(session.Ended.IsCancellationRequested);
        Assert.Equal(EndReason.AppClosing, session.EndReason);
        Assert.Null(_manager.Session);
        Assert.False(_manager.IsLinkOpen(invitation.Token));

        var (_, second) = JoinWithCorrectPin();
        _manager.Shutdown();
        Assert.Null(await second.Decision);
        Assert.Null(_manager.Pending);
    }

    [Fact]
    public void EsGibtNieZweiSitzungenGleichzeitig()
    {
        // Viele Threads versuchen gleichzeitig, mit der richtigen PIN hineinzukommen.
        var invitation = _manager.CreateInvitation();
        var accepted = 0;
        Parallel.For(0, 64, i =>
        {
            var result = _manager.SubmitPin(invitation.Token, $"Gast {i}", invitation.Pin, Ip);
            if (result.Status == JoinStatus.Accepted)
            {
                Interlocked.Increment(ref accepted);
            }
        });

        Assert.Equal(1, accepted);
    }

    // ---------- Name ----------

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void LeererName_WirdAbgewiesen_OhneFehlversuch(string? name)
    {
        var invitation = _manager.CreateInvitation();

        var result = _manager.SubmitPin(invitation.Token, name, invitation.Pin, Ip);

        Assert.Equal(JoinStatus.InvalidName, result.Status);
        Assert.Equal(0, invitation.FailedAttempts);
        Assert.Equal(InvitationState.Open, invitation.State);
    }

    [Fact]
    public void Name_WirdBereinigt()
    {
        var (_, request) = JoinWithCorrectPin("  Max\r\n‮Muster\t mann  ");
        Assert.Equal("Max Muster mann", request.Name);
    }

    [Fact]
    public void ZuLangerName_WirdAbgewiesen()
    {
        var invitation = _manager.CreateInvitation();
        var result = _manager.SubmitPin(invitation.Token, new string('a', NameRules.MaxLength + 1), invitation.Pin, Ip);
        Assert.Equal(JoinStatus.InvalidName, result.Status);
    }

    // ---------- Protokoll ----------

    [Fact]
    public void Notiz_LandetMitZeitImProtokoll()
    {
        _manager.Note("Internet-Freigabe beendet.");

        var entry = Assert.Single(_manager.Log.Snapshot(), e => e.Message == "Internet-Freigabe beendet.");
        Assert.Equal(_clock.GetUtcNow(), entry.Time);
        Assert.Throws<ArgumentException>(() => _manager.Note(" "));
    }

    [Fact]
    public void Protokoll_HaeltFest_WerVonWoWannVerbundenUndGetrennt()
    {
        var (_, request) = JoinWithCorrectPin();
        _manager.Approve(request.Id);
        _clock.Advance(TimeSpan.FromSeconds(75));
        _manager.EndSession(EndReason.HostEnded);

        var log = _manager.Log.Snapshot();
        var connected = Assert.Single(log, e => e.Message.Contains("ist verbunden"));
        var disconnected = Assert.Single(log, e => e.Message.StartsWith("Getrennt"));

        Assert.Contains("Max", connected.Message);
        Assert.Contains(Ip, connected.Message);
        Assert.Contains("Max", disconnected.Message);
        Assert.Contains(Ip, disconnected.Message);
        Assert.Contains("1 min 15 s", disconnected.Message);
        Assert.Equal(TimeSpan.FromSeconds(75), disconnected.Time - connected.Time);
    }

    [Fact]
    public void Protokoll_VermerktFalschePinMitAbsender_AberNieDiePinSelbst()
    {
        var invitation = _manager.CreateInvitation();
        _manager.SubmitPin(invitation.Token, "Max", WrongPin(invitation.Pin), Ip);
        _manager.SubmitPin(invitation.Token, "Max", invitation.Pin, Ip);

        var log = _manager.Log.Snapshot();
        Assert.Contains(log, e => e.Message.Contains("Falsche PIN") && e.Message.Contains(Ip));
        Assert.DoesNotContain(log, e => e.Message.Contains(invitation.Pin));
        Assert.DoesNotContain(log, e => e.Message.Contains(invitation.Token));
    }

    [Fact]
    public void Protokoll_VermerktAblehnung()
    {
        var (_, request) = JoinWithCorrectPin();
        _manager.Deny(request.Id);

        Assert.Contains(_manager.Log.Snapshot(), e => e.Message.Contains("abgelehnt") && e.Message.Contains("Max"));
    }
}
