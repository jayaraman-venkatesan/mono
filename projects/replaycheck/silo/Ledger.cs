namespace ReplayCheck.Silo;

public enum LedgerKind
{
    Authorized,
    Captured,
    Refunded,
}

public enum MergeKind
{
    OrderPlaced,
    OrderAccepted,
    PaymentCaptured,
}

public readonly record struct LedgerEvent(string Id, int Version, LedgerKind Kind, int Amount);

public readonly record struct MergeEvent(string Id, int Version, MergeKind Kind, int Amount);

public readonly record struct Ledger(int Captured, int Refunded, int Version)
{
    public int Net => Captured - Refunded;

    public static Ledger Empty => new(0, 0, 0);
}

public readonly record struct OrderRow(string State, int Captured, int Due)
{
    public static OrderRow Empty => new("", 0, 0);
}

public static class LedgerMath
{
    public static readonly LedgerEvent Authorized = new("e1", 1, LedgerKind.Authorized, 100);
    public static readonly LedgerEvent Captured = new("e2", 2, LedgerKind.Captured, 100);
    public static readonly LedgerEvent Refunded = new("e3", 3, LedgerKind.Refunded, 40);
    public static readonly LedgerEvent[] Stream = [Authorized, Captured, Refunded];

    public static readonly MergeEvent Payment = new("p1", 3, MergeKind.PaymentCaptured, 100);
    public static readonly MergeEvent Placed = new("o1", 1, MergeKind.OrderPlaced, 100);
    public static readonly MergeEvent Accepted = new("o2", 2, MergeKind.OrderAccepted, 0);

    public static Ledger Add(Ledger row, LedgerEvent e) => e.Kind switch
    {
        LedgerKind.Authorized => row with { Version = e.Version },
        LedgerKind.Captured => row with { Captured = row.Captured + e.Amount, Version = e.Version },
        LedgerKind.Refunded => row with { Refunded = row.Refunded + e.Amount, Version = e.Version },
        _ => throw new ArgumentOutOfRangeException(nameof(e), e.Kind, "unknown ledger event"),
    };

    public static Ledger ApplyIfNewer(Ledger row, LedgerEvent e) =>
        e.Version > row.Version ? Add(row, e) : row;

    public static Ledger Image(LedgerEvent e) => e.Kind switch
    {
        LedgerKind.Authorized => new Ledger(0, 0, e.Version),
        LedgerKind.Captured => new Ledger(e.Amount, 0, e.Version),
        LedgerKind.Refunded => new Ledger(0, e.Amount, e.Version),
        _ => throw new ArgumentOutOfRangeException(nameof(e), e.Kind, "unknown ledger event"),
    };

    public static Ledger Fold(IEnumerable<LedgerEvent> events)
    {
        var row = Ledger.Empty;
        foreach (var e in events.OrderBy(e => e.Version).ThenBy(e => e.Id, StringComparer.Ordinal))
            row = Add(row, e);
        return row;
    }

    public static OrderRow Apply(OrderRow row, MergeEvent e) => e.Kind switch
    {
        MergeKind.OrderPlaced => new OrderRow("placed", 0, e.Amount),
        MergeKind.OrderAccepted => row with { State = "accepted" },
        MergeKind.PaymentCaptured => row with { Captured = e.Amount, Due = 0 },
        _ => throw new ArgumentOutOfRangeException(nameof(e), e.Kind, "unknown merge event"),
    };

    public static OrderRow ApplyInVersionOrder(IEnumerable<MergeEvent> events)
    {
        var row = OrderRow.Empty;
        foreach (var e in events.OrderBy(e => e.Version).ThenBy(e => e.Id, StringComparer.Ordinal))
            row = Apply(row, e);
        return row;
    }
}
