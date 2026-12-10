using System.Globalization;

namespace Flow.Board;

static class Lag
{
    public const string JournalAttribute = "flow.journal";
    public const string AppliedAttribute = "flow.applied";

    public static int? Read(IReadOnlyList<StoredSpan> spans)
    {
        int? journal = null;
        int? applied = null;
        foreach (var span in spans)
        {
            if (Version(span, JournalAttribute) is int written)
                journal = journal is null ? written : Math.Max(journal.Value, written);
            if (Version(span, AppliedAttribute) is int caught)
                applied = applied is null ? caught : Math.Max(applied.Value, caught);
        }

        if (journal is null || applied is null)
            return null;
        return journal.Value - applied.Value;
    }

    static int? Version(StoredSpan span, string name)
    {
        if (!span.Attributes.TryGetValue(name, out var text))
            return null;
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
            return null;
        return value;
    }
}
