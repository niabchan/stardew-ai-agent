using System.Net;
using StardewMCP.Agent;
using SunnyG0;

var result = await SunnyG0Request.RunEntryAsync(args, RunSyntheticRoundAsync);
Console.WriteLine(result.Diagnostic);
return result.Status is RequestStatus.Offline or RequestStatus.Accepted ? 0 : 1;

static async Task<RequestResult> RunSyntheticRoundAsync()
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
        var scope = new SunnyIndoorScope(2, "synthetic-player", "synthetic-scene", "synthetic-load");
        using var adapter = new SunnyG0Request(scope, new HttpClientHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            UseCookies = false
        });
        adapter.Observe(new SunnyIndoorFacts(scope, Indoors: true, Revision: 9, Fresh: true,
            InTransition: false, WorldReady: true, InteractionReady: true, Posture: SunnyPosture.Standing,
            CurrentChair: new(null, false), CandidateChairId: "synthetic-chair-b", CandidateChair: new(true, true)),
            PendingDisposition.NoUnresolvedWork);

        var recall = new SunnyIndoorRecall(new SunnyIndoorHistoricalEntry[]
        {
            new SunnyIndoorHistoricalEntry.Selection(1, 7, SunnyHistoricalPostureIntention.Sit),
            new SunnyIndoorHistoricalEntry.ObservedPosture(2, 8, SunnyObservedPosture.Seated, 1)
        }, new[] { SunnyIndoorInterest.Seating });
        return await adapter.RunAsync(() => Environment.GetEnvironmentVariable("OPENAI_API_KEY"),
            recall, cancellation.Token);
    }
    finally
    {
        Console.CancelKeyPress -= onCancel;
    }
}
