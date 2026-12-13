namespace Sunny.Companion.Core;

// One immutable binding per session. The caller supplies a fresh load and instance ID.
public sealed record Scope(Guid Load, int Day, string Actor, Guid Instance, int RouteVersion)
{
    public bool Valid => Load != Guid.Empty && Day > 0 && !string.IsNullOrWhiteSpace(Actor)
        && Instance != Guid.Empty && RouteVersion > 0;
}

public enum Choice { Stay, WalkToYard }
public enum Source { Fixture, Script, Model }
public enum Selection { Rejected, StayOnly, ChoseStay, WalkSelected }

public sealed record View(Scope Scope, long Revision, int Minute, bool CanWalk);
public sealed record Offer(View View, long RoundId, int ExpiresAt, Source Source)
{
    public bool Allows(Choice choice) => choice == Choice.Stay ||
        (choice == Choice.WalkToYard && View.CanWalk);
}

// Serialized calls. Minutes are elapsed since midnight within one farm day (08:50 = 530).
// No clock, dispatch, provider or persistent storage. A selected walk ends this pilot session.
public sealed class DecisionSession
{
    private readonly Scope scope;
    private Offer? pending;
    private View? latest;
    private long round;
    private int wakeAt;
    private bool stopped;

    public DecisionSession(Scope scope)
    {
        if (scope is not { Valid: true })
            throw new ArgumentException("Invalid binding", nameof(scope));
        this.scope = scope;
    }

    public void Stop()
    {
        stopped = true;
        pending = null;
    }

    private bool Observe(View view)
    {
        if (stopped || view.Scope != scope || view.Minute is < 0 or > 1560 || view.Revision < 0 ||
            (latest is { } last && (view.Minute < last.Minute || view.Revision < last.Revision ||
                (view.Revision == last.Revision && view.CanWalk != last.CanWalk))))
        {
            Stop();
            return false;
        }

        latest = view;
        if (pending is { } offer &&
            (offer.View.Revision != view.Revision || view.Minute >= offer.ExpiresAt))
            pending = null;
        return true;
    }

    public Offer? Open(View view, Source source)
    {
        if (!Observe(view) || view.Minute < wakeAt || pending != null ||
            !Enum.IsDefined(typeof(Source), source))
            return null;
        return pending = new Offer(view, ++round, view.Minute + 10, source);
    }

    public Selection Select(Offer offer, Choice choice, View current)
    {
        if (!Observe(current) || pending == null || !ReferenceEquals(pending, offer))
            return Selection.Rejected;
        pending = null;
        if (!offer.Allows(choice))
            return Selection.Rejected;
        if (choice == Choice.WalkToYard)
        {
            Stop();
            return Selection.WalkSelected;
        }

        wakeAt = current.Minute + 30;
        return current.CanWalk ? Selection.ChoseStay : Selection.StayOnly;
    }
}
