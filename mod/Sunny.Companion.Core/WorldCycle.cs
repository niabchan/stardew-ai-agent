namespace Sunny.Companion.Core;

public sealed record WorldSample(FarmObservation Observation, ArchScene Scene, string YardWarp);
public enum WorldPhase { Loading, Waiting, Sampled, Preview, Stopped }

// Main-thread preview only. A sample never edits a map or permits transit.
public sealed class WorldCycle
{
    private readonly TrialGate gate;
    private long load;
    private ArchVisit? prior;
    private HashSet<ArchTile>? farm, yard;
    public WorldPhase Phase { get; private set; } = WorldPhase.Loading;

    public WorldCycle(TrialGate gate) => this.gate = gate;

    public bool Loaded(long generation, TrialEvidence? evidence)
    {
        if (Phase != WorldPhase.Loading || generation <= 0 || !gate.Check(evidence))
        {
            Stop();
            return false;
        }
        load = generation;
        Phase = WorldPhase.Waiting;
        return true;
    }

    public void Invalidate()
    {
        prior = null;
        farm = yard = null;
        if (Phase != WorldPhase.Stopped && Phase != WorldPhase.Loading)
            Phase = WorldPhase.Waiting;
    }

    public void Stop()
    {
        gate.Stop();
        Invalidate();
        Phase = WorldPhase.Stopped;
    }

    public string? Sample(TrialEvidence? evidence, WorldSample? sample, ArchContent? content)
    {
        if (!gate.Check(evidence))
        {
            Stop();
            return null;
        }
        if (Phase is WorldPhase.Loading or WorldPhase.Stopped)
            return null;

        var previous = prior;
        var oldFarm = farm;
        var oldYard = yard;
        Invalidate();
        if (sample?.Scene is not { } scene || content is null ||
            sample.Observation is not { Finding: FarmFinding.Observed, Owner: Guid id } observation ||
            id == Guid.Empty)
            return null;
        if (scene.Load != load)
        {
            Stop();
            return null;
        }
        var visit = FarmArch.Plan(scene);
        if (visit is null || visit.Building.Id != id.ToString("D") ||
            visit.Building.Door != observation.Door || visit.FarmLanding != observation.Landing)
            return null;
        string? preview = content.Bind(sample.YardWarp, visit, scene);
        if (preview is null)
            return null;

        farm = new HashSet<ArchTile>(scene.FarmFloor);
        yard = new HashSet<ArchTile>(scene.YardFloor);
        prior = visit;
        Phase = WorldPhase.Sampled;
        if (previous != visit || oldFarm?.SetEquals(farm) != true || oldYard?.SetEquals(yard) != true)
            return null;
        Phase = WorldPhase.Preview;
        return preview;
    }
}
