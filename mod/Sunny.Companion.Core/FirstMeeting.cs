namespace Sunny.Companion.Core;

public enum MeetingPhase { Waiting, Present, Greeted, Stopped }

public sealed record MeetingFrame(string Folder, ulong SaveId, string Location, int Time,
    bool SinglePlayer, bool Free, int ExistingSunny, ArchTile Player, long Milliseconds);

// A single main-thread rehearsal. Fixed positions are relative to the player at first sight.
public sealed class FirstMeeting
{
    private readonly TrialGate gate = new();
    private TrialBinding? binding;
    private long started, last;
    public MeetingPhase Phase { get; private set; } = MeetingPhase.Waiting;
    public ArchTile? Spot { get; private set; }
    public const long LimitMs = 90_000;

    public bool Begin(TrialBinding? approval, TrialEvidence? evidence)
    {
        if (!gate.Begin(approval, evidence))
            return Stop();
        binding = approval;
        return true;
    }

    public bool Verify(TrialEvidence? evidence) => gate.Check(evidence) || Stop();

    public bool Observe(TrialEvidence? evidence, MeetingFrame? frame, Func<ArchTile, bool> clear)
    {
        if (!Verify(evidence) || binding is null || frame is null ||
            frame.SaveId != binding.SaveId || frame.Folder != binding.Folder ||
            frame.Location != "Farm" || frame.Time < 600 || frame.Time >= 800 ||
            !frame.SinglePlayer || !frame.Free || frame.ExistingSunny != 0 ||
            frame.Milliseconds < last || frame.Player.X < 0 || frame.Player.Y < 0 ||
            frame.Player.X > int.MaxValue - 3 || frame.Player.Y > int.MaxValue - 3)
            return Stop();
        last = frame.Milliseconds;
        var p = frame.Player;
        try
        {
            if (Phase == MeetingPhase.Waiting)
            {
                foreach (var delta in new ArchTile[] { new(0,-1), new(1,0), new(-1,0), new(0,1) })
                {
                    var near = new ArchTile(p.X + delta.X, p.Y + delta.Y);
                    var spot = new ArchTile(near.X + delta.X, near.Y + delta.Y);
                    if (spot.X < 0 || spot.Y < 0 || !clear(near) || !clear(spot))
                        continue;
                    if (Phase != MeetingPhase.Waiting)
                        return Stop();
                    Spot = spot;
                    Phase = MeetingPhase.Present;
                    started = last;
                    return true;
                }
                return Stop();
            }
            if (last - started >= LimitMs || Spot is not ArchTile tile ||
                tile == p || !clear(tile) || Phase == MeetingPhase.Stopped)
                return Stop();
            return true;
        }
        catch
        {
            return Stop();
        }
    }

    public bool Greet(TrialEvidence? evidence, MeetingFrame frame, Func<ArchTile, bool> clear)
    {
        if (Phase != MeetingPhase.Present || !Observe(evidence, frame, clear) || Spot is not ArchTile spot)
            return false;
        if (Math.Abs((long)frame.Player.X - spot.X) + Math.Abs((long)frame.Player.Y - spot.Y) != 1)
            return false;
        Phase = MeetingPhase.Greeted;
        return true;
    }

    public bool Stop()
    {
        gate.Stop();
        binding = null;
        Spot = null;
        Phase = MeetingPhase.Stopped;
        return false;
    }
}
