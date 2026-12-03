using System.Net;
using StardewMCP.Agent;
using SunnyG0;

if (SunnyG0Request.IsBoundedLifeMode(args))
{
    var life = await WithSyntheticFixtureAsync((adapter, facts, recall, cancellation) =>
        adapter.RunBoundedLifeAsync(new SyntheticPostureWorld(facts), ReadCredential, recall, cancellation),
        freshScope: true);
    foreach (var line in life.Diagnostics)
        Console.WriteLine(line);
    return life.Status == RequestStatus.Accepted ? 0 : 1;
}

if (SunnyG0Request.IsFeedbackMode(args))
{
    var feedback = await WithSyntheticFixtureAsync((adapter, facts, recall, cancellation) =>
        adapter.RunFeedbackAsync(new SyntheticPostureWorld(facts), ReadCredential, recall, cancellation));
    foreach (var line in feedback.Diagnostics)
        Console.WriteLine(line);
    return feedback.Status == RequestStatus.Accepted ? 0 : 1;
}

if (SunnyG0Request.IsTwoRoundMode(args))
{
    var bounded = await WithSyntheticFixtureAsync((adapter, facts, recall, cancellation) =>
        adapter.RunTwoRoundsAsync(facts, ReadCredential, recall, cancellation));
    foreach (var line in bounded.Diagnostics)
        Console.WriteLine(line);
    return bounded.Status == RequestStatus.Accepted ? 0 : 1;
}

var result = await SunnyG0Request.RunEntryAsync(args, () =>
    WithSyntheticFixtureAsync((adapter, facts, recall, cancellation) =>
    {
        adapter.Observe(facts, PendingDisposition.NoUnresolvedWork);
        return adapter.RunAsync(ReadCredential, recall, cancellation);
    }));
Console.WriteLine(result.Diagnostic);
return result.Status is RequestStatus.Offline or RequestStatus.Accepted ? 0 : 1;

static string? ReadCredential() => Environment.GetEnvironmentVariable("OPENAI_API_KEY");

static async Task<T> WithSyntheticFixtureAsync<T>(
    Func<SunnyG0Request, SunnyIndoorFacts, SunnyIndoorRecall, CancellationToken, Task<T>> run, bool freshScope = false)
{
    using var cancellation = new CancellationTokenSource();
    ConsoleCancelEventHandler onCancel = (_, args) =>
    {
        args.Cancel = true;
        cancellation.Cancel();
    };
    Console.CancelKeyPress += onCancel;
    try
    {
        var scope = new SunnyIndoorScope(2, "synthetic-player", "synthetic-scene",
            freshScope ? $"synthetic-load-{Guid.NewGuid():N}" : "synthetic-load");
        using var adapter = new SunnyG0Request(scope, new HttpClientHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            UseCookies = false
        });
        var facts = new SunnyIndoorFacts(scope, Indoors: true, Revision: 9, Fresh: true,
            InTransition: false, WorldReady: true, InteractionReady: true, Posture: SunnyPosture.Standing,
            CurrentChair: new(null, false), CandidateChairId: "synthetic-chair-b", CandidateChair: new(true, true));

        var recall = new SunnyIndoorRecall(new SunnyIndoorHistoricalEntry[]
        {
            new SunnyIndoorHistoricalEntry.Selection(1, 7, SunnyHistoricalPostureIntention.Sit),
            new SunnyIndoorHistoricalEntry.ObservedPosture(2, 8, SunnyObservedPosture.Seated, 1)
        }, new[] { SunnyIndoorInterest.Seating });
        return await run(adapter, facts, recall, cancellation.Token);
    }
    finally
    {
        Console.CancelKeyPress -= onCancel;
    }
}
