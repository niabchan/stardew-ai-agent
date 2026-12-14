namespace Sunny.Companion.Core;

// Only trusted host observations may supply these values. A save name alone
// never identifies a snapshot. No production evidence provider exists yet.
public sealed record TrialBinding(string Folder, ulong SaveId, string SnapshotSha256, string BuildSha256);
public sealed record TrialEvidence(TrialBinding Binding, int SaveCount, bool Isolated,
    bool CloudOff, bool BackupVerified, bool SinglePlayer, bool ModsVerified);

public sealed class TrialGate
{
    private enum Stage { Fresh, Active, Stopped }
    private readonly object sync = new();
    private Stage stage;
    private TrialBinding? approved;

    private static bool Digest(string? s) => s is { Length: 64 } && s.All(Uri.IsHexDigit);
    private static bool Valid(TrialBinding? b) =>
        b is { SaveId: > 0, Folder: { Length: > 5 } } &&
        b.Folder.StartsWith("Test_", StringComparison.Ordinal) &&
        b.Folder.All(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '_') &&
        Digest(b.SnapshotSha256) && Digest(b.BuildSha256);

    // A null approval is the default. A failed check consumes the whole session.
    public bool Begin(TrialBinding? exactRunApproval, TrialEvidence? observed)
    {
        lock (sync)
        {
            if (stage != Stage.Fresh || !Valid(exactRunApproval))
                return Stop();
            approved = exactRunApproval;
            stage = Stage.Active;
            return Check(observed);
        }
    }

    public bool Check(TrialEvidence? observed)
    {
        lock (sync)
        {
            if (stage == Stage.Active && observed is { SaveCount: 1, Isolated: true,
                CloudOff: true, BackupVerified: true, SinglePlayer: true, ModsVerified: true }
                && observed.Binding == approved)
                return true;
            return Stop();
        }
    }

    public bool Stop()
    {
        lock (sync)
        {
            stage = Stage.Stopped;
            approved = null;
            return false;
        }
    }
}
