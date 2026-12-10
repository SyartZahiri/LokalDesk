using System.ComponentModel;
using System.Media;
using System.Windows;
using System.Windows.Threading;

namespace LokalDesk;

/// <summary>
/// Die Bestätigung am PC. «Ablehnen» ist die Vorgabe für Enter und Esc, und «Erlauben» wird
/// erst nach einem Moment anklickbar. So erlaubt niemand versehentlich, weil der Dialog
/// mitten ins Tippen oder Klicken platzt.
/// </summary>
public partial class ApprovalDialog : Window
{
    private static readonly TimeSpan AllowDelay = TimeSpan.FromSeconds(1.5);
    private readonly DispatcherTimer _enableTimer = new() { Interval = AllowDelay };
    private bool _decided;
    private bool _closeRequested;

    public ApprovalDialog(Guid requestId, string name, string remoteAddress)
    {
        InitializeComponent();
        RequestId = requestId;
        HeadlineText.Text = $"{name} ({remoteAddress}) möchte zugreifen";

        _enableTimer.Tick += (_, _) =>
        {
            _enableTimer.Stop();
            AllowButton.IsEnabled = true;
        };

        Loaded += (_, _) =>
        {
            DenyButton.Focus();
            _enableTimer.Start();
            SystemSounds.Exclamation.Play();
        };
        Closing += OnClosing;
    }

    public Guid RequestId { get; }

    /// <summary>true = erlaubt, false = abgelehnt (auch beim Schliessen über das X).</summary>
    public event Action<bool>? Decided;

    /// <summary>Schliesst, ohne eine Entscheidung zu melden (die Anfrage hat sich erledigt).</summary>
    public void CloseSilently()
    {
        _decided = true;
        _enableTimer.Stop();
        CloseOnce();
    }

    private void CloseOnce()
    {
        if (!_closeRequested)
        {
            _closeRequested = true;
            Close();
        }
    }

    private void AllowButton_Click(object sender, RoutedEventArgs e) => Decide(true);

    private void DenyButton_Click(object sender, RoutedEventArgs e) => Decide(false);

    private void Decide(bool allow)
    {
        if (_decided)
        {
            return;
        }

        _decided = true;
        _enableTimer.Stop();
        Decided?.Invoke(allow);
        CloseOnce();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        _closeRequested = true;
        if (!_decided)
        {
            _decided = true;
            _enableTimer.Stop();
            Decided?.Invoke(false);
        }
    }
}
