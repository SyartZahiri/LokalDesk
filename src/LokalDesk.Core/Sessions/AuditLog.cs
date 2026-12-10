namespace LokalDesk.Core.Sessions;

/// <summary>
/// Protokoll im Arbeitsspeicher: wer, von welcher IP, wann verbunden und getrennt.
/// Es wird nichts auf die Festplatte geschrieben.
/// </summary>
public sealed class AuditLog
{
    private const int MaxEntries = 500;
    private readonly object _gate = new();
    private readonly List<AuditEntry> _entries = new();

    public event Action<AuditEntry>? Added;

    public IReadOnlyList<AuditEntry> Snapshot()
    {
        lock (_gate)
        {
            return _entries.ToArray();
        }
    }

    internal void Add(AuditEntry entry)
    {
        lock (_gate)
        {
            if (_entries.Count >= MaxEntries)
            {
                _entries.RemoveAt(0);
            }

            _entries.Add(entry);
        }

        Added?.Invoke(entry);
    }
}
