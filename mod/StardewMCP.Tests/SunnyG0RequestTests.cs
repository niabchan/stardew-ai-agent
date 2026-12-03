using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StardewMCP.Agent;
using SunnyG0;
using Xunit;
using Xunit.Abstractions;

namespace StardewMCP.Tests;

public sealed class SunnyG0RequestTests
{
    private readonly ITestOutputHelper output;

    public SunnyG0RequestTests(ITestOutputHelper output) => this.output = output;

    private const string FakeKey = "fake-key-do-not-log";
    private static readonly SunnyIndoorScope Scope = new(2, "synthetic-player", "synthetic-scene", "synthetic-load");
    private static readonly SunnyIndoorFacts Facts = new(Scope, Indoors: true, Revision: 9, Fresh: true,
        InTransition: false, WorldReady: true, InteractionReady: true, Posture: SunnyPosture.Standing,
        CurrentChair: new(null, false), CandidateChairId: "synthetic-chair-b", CandidateChair: new(true, true));

    [Fact]
    public void DefaultDeadlineIs120SecondsWithoutStartingAnAttempt()
    {
        var handler = Fake("");
        using var adapter = Open(handler);
        Assert.Equal(TimeSpan.FromSeconds(120), adapter.Deadline);
        Assert.Equal(0, handler.Sends);
    }

    [Theory]
    [InlineData("q1", "StayRecorded", "Stay")]
    [InlineData("q2", "PostureSelectedNotExecuted", "Sit")]
    public async Task AcceptsBothVoluntaryChoicesAndSendsExactConfiguration(string label, string session, string intention)
    {
        var handler = Fake(Reply("{\"choice\":\"" + label + "\"}"));
        using var adapter = Open(handler);
        var result = await adapter.RunAsync(() => FakeKey);

        Assert.Equal(RequestStatus.Accepted, result.Status);
        Assert.Equal(ModelResponseStatus.Submitted, result.Handoff);
        Assert.Equal(session, result.Session.ToString());
        Assert.Equal(intention, result.Intention.ToString());
        Assert.Equal("gpt-6-luna", result.Model);
        Assert.Equal(123, result.PromptTokens);
        Assert.Equal(8, result.CompletionTokens);
        Assert.Equal(1, result.Attempts);
        AssertTiming(result, headersObserved: true);
        Assert.Equal(1, handler.Sends);
        Assert.Equal("POST", handler.Method);
        Assert.Equal("https://api.openai.com/v1/chat/completions", handler.Uri);
        Assert.Equal("Bearer " + FakeKey, handler.Authorization);
        Assert.Equal("application/json", handler.MediaType);

        using var body = JsonDocument.Parse(handler.Body!);
        var root = body.RootElement;
        Assert.Equal(new[] { "model", "messages", "n", "stream", "store", "service_tier",
            "reasoning_effort", "max_completion_tokens" }, root.EnumerateObject().Select(p => p.Name));
        Assert.Equal("gpt-6-luna", root.GetProperty("model").GetString());
        Assert.Equal(1, root.GetProperty("n").GetInt32());
        Assert.False(root.GetProperty("stream").GetBoolean());
        Assert.False(root.GetProperty("store").GetBoolean());
        Assert.Equal("default", root.GetProperty("service_tier").GetString());
        Assert.Equal("none", root.GetProperty("reasoning_effort").GetString());
        Assert.Equal(64, root.GetProperty("max_completion_tokens").GetInt32());
        var messages = root.GetProperty("messages");
        Assert.Equal(2, messages.GetArrayLength());
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Contains("STAY means choosing to remain as you are and is equally valid.",
            messages[0].GetProperty("content").GetString()!);
        Assert.Equal("user", messages[1].GetProperty("role").GetString());
        Assert.Equal(
            "{\"synthetic\":true,\"current\":{\"readiness\":\"Ready\",\"posture\":\"Standing\",\"currentChair\":{\"id\":null,\"present\":false}," +
            "\"candidateChairId\":\"chair-b\",\"candidateChair\":{\"available\":true,\"reachable\":true},\"weather\":\"Unknown\",\"tvAvailability\":\"Unknown\"}," +
            "\"offers\":[{\"label\":\"q1\",\"intention\":\"STAY\",\"chairId\":null},{\"label\":\"q2\",\"intention\":\"SIT\",\"chairId\":\"chair-b\"}]," +
            "\"history\":[],\"interests\":[]}", messages[1].GetProperty("content").GetString());
        Assert.Equal(session == "StayRecorded" ? RoundStatus.HeldByStay : RoundStatus.Unavailable,
            adapter.Observe(Facts with { Revision = 10 }, PendingDisposition.NoUnresolvedWork).Status);
        Assert.Equal(RequestStatus.AlreadyRun, (await adapter.RunAsync(() => throw new Exception())).Status);
        Assert.Equal(1, handler.Sends);
    }

    [Fact]
    public async Task StandaloneSyntheticFixtureSends1414Bytes()
    {
        var handler = Fake(Reply("{\"choice\":\"q1\"}"));
        using var adapter = Open(handler);
        var recall = new SunnyIndoorRecall(new SunnyIndoorHistoricalEntry[]
        {
            new SunnyIndoorHistoricalEntry.Selection(1, 7, SunnyHistoricalPostureIntention.Sit),
            new SunnyIndoorHistoricalEntry.ObservedPosture(2, 8, SunnyObservedPosture.Seated, 1)
        }, new[] { SunnyIndoorInterest.Seating });

        Assert.Equal(RequestStatus.Accepted, (await adapter.RunAsync(() => FakeKey, recall)).Status);
        Assert.Equal(1414, handler.Body!.Length);
        Assert.Equal(1, handler.Sends);
    }

    [Theory]
    [InlineData()]
    [InlineData("--LIVE-ONCE")]
    [InlineData("--live-once", "extra")]
    [InlineData(" --live-once")]
    public async Task EntryPreflightDoesNotInvokeLiveComposition(params string[] args)
    {
        var result = await SunnyG0Request.RunEntryAsync(args, () => throw new Exception("Live composition invoked"));
        Assert.Equal(args.Length == 0 ? RequestStatus.Offline : RequestStatus.InvalidArguments, result.Status);
        Assert.Equal(0, result.Attempts);
        Assert.Equal(default(AttemptTiming), result.Timing);
        AssertTiming(result, headersObserved: false);
    }

    [Fact]
    public async Task EntryPreflightAcceptsOnlyExactFlagWithFakeComposition()
    {
        var handler = Fake(Reply("{\"choice\":\"q1\"}"));
        using var adapter = Open(handler);
        Assert.Equal(RequestStatus.Accepted, (await SunnyG0Request.RunEntryAsync(new[] { "--live-once" },
            () => adapter.RunAsync(() => FakeKey))).Status);
        Assert.Equal(1, handler.Sends);
    }

    [Fact]
    public async Task UnavailableRoundMakesNoSendAndCannotBeReplaced()
    {
        var handler = Fake(Reply("{\"choice\":\"q1\"}"));
        using var adapter = new SunnyG0Request(Scope, handler);
        Assert.Equal(RoundStatus.Unavailable,
            adapter.Observe(Facts with { Fresh = false }, PendingDisposition.NoUnresolvedWork).Status);
        Assert.Equal(RequestStatus.NoOpenRound, (await adapter.RunAsync(() => throw new Exception())).Status);
        adapter.Observe(Facts, PendingDisposition.NoUnresolvedWork);
        Assert.Equal(RequestStatus.AlreadyRun, (await adapter.RunAsync(() => throw new Exception())).Status);
        Assert.Equal(0, handler.Sends);
    }

    [Fact]
    public async Task ExpiredOriginalBatchRejectsEvenWhenOffersRecur()
    {
        var reply = NewReplySource();
        var handler = new Handler(_ => reply.Task);
        using var adapter = Open(handler);
        var run = adapter.RunAsync(() => FakeKey);
        Assert.Equal(1, handler.Sends);
        Assert.Equal(RequestStatus.AlreadyRun, (await adapter.RunAsync(() => throw new Exception())).Status);
        Assert.Equal(RoundStatus.Open, adapter.Observe(Facts with { Revision = 10 },
            PendingDisposition.NoUnresolvedWork).Status);
        reply.SetResult(Response(Reply("{\"choice\":\"q2\"}")));
        var result = await run;
        Assert.Equal(RequestStatus.SessionRejected, result.Status);
        Assert.Equal(ModelResponseStatus.Submitted, result.Handoff);
        Assert.Equal(SelectionResult.Rejected, result.Session);
        Assert.Null(result.Intention);
        AssertRoundStillOpen(adapter);
        Assert.Equal(1, handler.Sends);
    }

    [Fact]
    public async Task ProjectsAllHistoryVariantsAndOptionalFieldsInOrder()
    {
        var handler = Fake(Reply("{\"choice\":\"q1\"}"));
        using var adapter = new SunnyG0Request(Scope, handler);
        adapter.Observe(Facts with { Posture = SunnyPosture.Unknown, CandidateChair = new(false, null),
            FarmDay = 99, Clock = 900, MorningCue = true, WorldReady = null }, PendingDisposition.NoUnresolvedWork);
        var recall = new SunnyIndoorRecall(new SunnyIndoorHistoricalEntry[]
        {
            new SunnyIndoorHistoricalEntry.Observation(1, 5, SunnyWeather.Unknown, SunnyPosture.Unknown),
            new SunnyIndoorHistoricalEntry.Selection(2, 6, SunnyHistoricalPostureIntention.Stand),
            new SunnyIndoorHistoricalEntry.ObservedPosture(3, 7, SunnyObservedPosture.Standing, 2),
            new SunnyIndoorHistoricalEntry.ObservedPosture(4, 8, SunnyObservedPosture.Seated)
        }, new[] { SunnyIndoorInterest.Television, SunnyIndoorInterest.Seating });

        Assert.Equal(RequestStatus.Accepted, (await adapter.RunAsync(() => FakeKey, recall)).Status);
        using var request = JsonDocument.Parse(handler.Body!);
        Assert.Equal(
            "{\"synthetic\":true,\"current\":{\"readiness\":\"Unknown\",\"posture\":\"Unknown\",\"currentChair\":{\"id\":null,\"present\":null}," +
            "\"candidateChairId\":null,\"candidateChair\":{\"available\":false,\"reachable\":null},\"weather\":\"Unknown\",\"tvAvailability\":\"Unknown\"}," +
            "\"offers\":[{\"label\":\"q1\",\"intention\":\"STAY\",\"chairId\":null}]," +
            "\"history\":[{\"kind\":\"Observation\",\"sourceKey\":1,\"sourceRevision\":5,\"weather\":\"Unknown\",\"posture\":\"Unknown\",\"farmDay\":null}," +
            "{\"kind\":\"Selection\",\"sourceKey\":2,\"sourceRevision\":6,\"intention\":\"Stand\",\"disposition\":\"SelectedNotExecuted\"}," +
            "{\"kind\":\"ObservedPosture\",\"sourceKey\":3,\"sourceRevision\":7,\"posture\":\"Standing\",\"relatedSelectionKey\":2}," +
            "{\"kind\":\"ObservedPosture\",\"sourceKey\":4,\"sourceRevision\":8,\"posture\":\"Seated\",\"relatedSelectionKey\":null}]," +
            "\"interests\":[\"Television\",\"Seating\"]}",
            request.RootElement.GetProperty("messages")[1].GetProperty("content").GetString());
    }

    [Theory]
    [InlineData("chair")]
    [InlineData("weather")]
    [InlineData("history")]
    [InlineData("interest")]
    public async Task InvalidProjectionStopsBeforeCredentialRead(string field)
    {
        var handler = Fake("");
        using var adapter = new SunnyG0Request(Scope, handler);
        adapter.Observe(Facts with
        {
            CandidateChairId = field == "chair" ? "private-chair" : Facts.CandidateChairId,
            Weather = field == "weather" ? (SunnyWeather)99 : SunnyWeather.Unknown
        }, PendingDisposition.NoUnresolvedWork);
        var recall = new SunnyIndoorRecall(
            field == "history" ? new[] { new SunnyIndoorHistoricalEntry.Observation(
                10000, 1, SunnyWeather.Unknown, SunnyPosture.Unknown) } : Array.Empty<SunnyIndoorHistoricalEntry>(),
            field == "interest" ? new[] { (SunnyIndoorInterest)99 } : Array.Empty<SunnyIndoorInterest>());
        Assert.Equal(RequestStatus.InvalidProjection, (await adapter.RunAsync(() => throw new Exception(), recall)).Status);
        Assert.Equal(0, handler.Sends);
    }

    [Theory]
    [InlineData("{}", "InvalidEnvelope")]
    [InlineData("[", "InvalidEnvelope")]
    [InlineData("{\"choices\":[],\"cho\\u0069ces\":[]}", "InvalidEnvelope")]
    [InlineData("{\"error\":{\"message\":\"raw-secret\"}}", "ProviderError")]
    [InlineData("{\"choices\":[{},{}]}", "InvalidEnvelope")]
    [InlineData("{\"choices\":[{\"index\":1,\"finish_reason\":\"stop\",\"message\":{\"role\":\"assistant\",\"content\":\"{}\"}}]}", "InvalidEnvelope")]
    [InlineData("{\"choices\":[{\"index\":0,\"message\":{\"role\":\"assistant\",\"content\":\"{}\"}}]}", "Incomplete")]
    public async Task InvalidEnvelopeDoesNotReachHandoff(string envelope, string status)
    {
        using var adapter = Open(Fake(envelope));
        var result = await adapter.RunAsync(() => FakeKey);
        Assert.Equal(status, result.Status.ToString());
        Assert.Null(result.Handoff);
        Assert.Null(result.Session);
        AssertRoundStillOpen(adapter);
    }

    [Theory]
    [InlineData("length", "", "Incomplete")]
    [InlineData("content_filter", "", "Refused")]
    [InlineData("stop", ",\"refusal\":\"raw-secret\"", "Refused")]
    [InlineData("stop", ",\"refusal\":false", "Refused")]
    [InlineData("tool_calls", "", "UnexpectedTool")]
    [InlineData("stop", ",\"tool_calls\":{}", "UnexpectedTool")]
    [InlineData("stop", ",\"tool_calls\":[null]", "UnexpectedTool")]
    [InlineData("stop", ",\"function_call\":null", "UnexpectedTool")]
    [InlineData("stop", ",\"audio\":{}", "InvalidEnvelope")]
    [InlineData("stop", ",\"content\":\"duplicate\"", "InvalidEnvelope")]
    public async Task ValidLookingChoiceCannotOverrideIneligibleEnvelope(string finish, string extra, string status)
    {
        using var adapter = Open(Fake(Reply("{\"choice\":\"q2\"}", finish, extra)));
        var result = await adapter.RunAsync(() => FakeKey);
        Assert.Equal(status, result.Status.ToString());
        Assert.Null(result.Handoff);
        Assert.Null(result.Intention);
        AssertRoundStillOpen(adapter);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[{\"type\":\"text\",\"text\":\"{}\"}]")]
    [InlineData("\"\\uD800\"")]
    public async Task RequiresOneDecodableString(string content)
    {
        using var adapter = Open(Fake(ReplyWithContent(content)));
        Assert.Equal(RequestStatus.InvalidEnvelope, (await adapter.RunAsync(() => FakeKey)).Status);
        AssertRoundStillOpen(adapter);
    }

    [Theory]
    [InlineData(" ", "Absent")]
    [InlineData("{", "MalformedJson")]
    [InlineData("```json\n{\"choice\":\"q2\"}\n```", "MalformedJson")]
    [InlineData("{\"choice\":\"Q2\"}", "InvalidChoice")]
    public async Task DelegatesEligibleTextUnchanged(string text, string expected)
    {
        using var adapter = Open(Fake(Reply(text)));
        var result = await adapter.RunAsync(() => FakeKey);
        Assert.Equal(RequestStatus.InvalidDecision, result.Status);
        Assert.Equal(expected, result.Handoff.ToString());
        AssertRoundStillOpen(adapter);
    }

    [Theory]
    [InlineData(256, true)]
    [InlineData(257, false)]
    public async Task PreservesDecisionResponseLengthBoundary(int length, bool accepted)
    {
        using var adapter = Open(Fake(Reply("{\"choice\":\"q2\"}".PadRight(length))));
        var result = await adapter.RunAsync(() => FakeKey);
        Assert.Equal(accepted ? RequestStatus.Accepted : RequestStatus.InvalidDecision, result.Status);
        Assert.Equal(accepted ? ModelResponseStatus.Submitted : ModelResponseStatus.Oversized, result.Handoff);
    }

    [Theory]
    [InlineData(2048, true)]
    [InlineData(2049, false)]
    public void EnforcesExactSerializedRequestByteBudget(int length, bool expected)
        => Assert.Equal(expected, SunnyG0Request.WithinRequestBudget(length));

    [Theory]
    [InlineData(16384, true)]
    [InlineData(16385, false)]
    public async Task EnforcesExactEnvelopeByteBudget(int length, bool accepted)
    {
        using var adapter = Open(Fake(Reply("{\"choice\":\"q2\"}").PadRight(length)));
        var result = await adapter.RunAsync(() => FakeKey);
        Assert.Equal(accepted ? RequestStatus.Accepted : RequestStatus.ResponseTooLarge, result.Status);
        if (!accepted)
            AssertRoundStillOpen(adapter);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellationOrTimeoutWinsAgainstLateHeaders(bool cancel)
    {
        var reply = NewReplySource();
        var handler = new Handler(_ => reply.Task);
        using var adapter = Open(handler, cancel ? TimeSpan.FromSeconds(10) : TimeSpan.FromMilliseconds(100));
        using var cancellation = new CancellationTokenSource();
        var run = adapter.RunAsync(() => FakeKey, cancellation: cancellation.Token);
        Assert.Equal(1, handler.Sends);
        if (cancel)
            cancellation.Cancel();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(cancel ? RequestStatus.Cancelled : RequestStatus.Timeout, result.Status);
        Assert.Equal(1, result.Attempts);
        AssertTiming(result, headersObserved: false);
        if (!cancel)
            Assert.True(result.Timing.ElapsedMilliseconds > 0);
        var terminalDiagnostic = result.Diagnostic;
        using var late = new DelayedBody(Reply("{\"choice\":\"q2\"}"));
        reply.SetResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(late) });
        await late.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(late.Reading.Task.IsCompleted);
        Assert.Equal(terminalDiagnostic, result.Diagnostic);
        await AssertNoSelectionOrRetry(adapter, handler, result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationOrTotalDeadlineCoversBodyAndRejectsLateRead(bool cancel)
    {
        using var stream = new DelayedBody(Reply("{\"choice\":\"q2\"}"));
        var handler = new Handler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StreamContent(stream) }));
        using var adapter = Open(handler, cancel ? TimeSpan.FromSeconds(10) : TimeSpan.FromMilliseconds(200));
        using var cancellation = new CancellationTokenSource();
        var run = adapter.RunAsync(() => FakeKey, cancellation: cancellation.Token);
        await stream.Reading.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (cancel)
            cancellation.Cancel();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(cancel ? RequestStatus.Cancelled : RequestStatus.Timeout, result.Status);
        Assert.Equal(1, result.Attempts);
        AssertTiming(result, headersObserved: true);
        if (!cancel)
            Assert.True(result.Timing.ElapsedMilliseconds > 0);
        var terminalDiagnostic = result.Diagnostic;
        stream.Release.SetResult(true);
        await stream.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(terminalDiagnostic, result.Diagnostic);
        await AssertNoSelectionOrRetry(adapter, handler, result);
    }

    [Fact]
    public async Task PreCancelledAndMissingCredentialsMakeNoSend()
    {
        var cancelled = Fake("");
        using var first = Open(cancelled);
        Assert.Equal(RequestStatus.Cancelled, (await first.RunAsync(() => throw new Exception(),
            cancellation: new CancellationToken(true))).Status);
        Assert.Equal(0, cancelled.Sends);

        var missing = Fake("");
        using var second = Open(missing);
        Assert.Equal(RequestStatus.MissingCredential, (await second.RunAsync(() => "bad\nkey")).Status);
        Assert.Equal(0, missing.Sends);
    }

    [Theory]
    [InlineData("transport", "TransportFailure")]
    [InlineData("http", "ProviderError")]
    [InlineData("body", "InvalidDecision")]
    public async Task DiagnosticsExcludeRawResponseErrorsAndCredentials(string kind, string status)
    {
        HttpResponseMessage ResponseWithRawHeader(string body, HttpStatusCode code = HttpStatusCode.OK)
        {
            var response = Response(body, code);
            response.Headers.Add("X-Fake-Private-Header", "raw-header-secret");
            return response;
        }

        var handler = kind switch
        {
            "transport" => new Handler(_ => throw new HttpRequestException("raw-secret " + FakeKey)),
            "http" => new Handler(_ => Task.FromResult(ResponseWithRawHeader("raw-secret", HttpStatusCode.BadRequest))),
            _ => new Handler(_ => Task.FromResult(ResponseWithRawHeader(Reply("raw-secret", model: "raw-secret"))))
        };
        using var adapter = Open(handler);
        var result = await adapter.RunAsync(() => FakeKey);
        Assert.Equal(status, result.Status.ToString());
        AssertTiming(result, headersObserved: kind != "transport");
        Assert.DoesNotContain("raw-secret", result.Diagnostic);
        Assert.DoesNotContain("X-Fake-Private-Header", result.Diagnostic);
        Assert.DoesNotContain("raw-header-secret", result.Diagnostic);
        Assert.DoesNotContain(FakeKey, result.Diagnostic);
        Assert.Contains("model=unknown", result.Diagnostic);
        Assert.Null(result.Intention);
        AssertRoundStillOpen(adapter);
    }

    [Theory]
    [InlineData("q1", "StayRecorded")]
    [InlineData("q2", "PostureSelectedNotExecuted")]
    public async Task BoundedRunHoldsThenSendsOnlyTheChangedWeatherProjection(string secondLabel, string selection)
    {
        var bodies = new List<byte[]>();
        var labels = new Queue<string>(new[] { "q1", secondLabel });
        Handler handler = null!;
        handler = new Handler(_ =>
        {
            bodies.Add(handler.Body!);
            var choice = JsonSerializer.Serialize(new { choice = labels.Dequeue() });
            return Task.FromResult(Response(Reply(choice)));
        });
        using var bounded = new SunnyG0Request(Scope, handler);
        var recall = new SunnyIndoorRecall(new SunnyIndoorHistoricalEntry[]
        {
            new SunnyIndoorHistoricalEntry.Selection(1, 7, SunnyHistoricalPostureIntention.Sit),
            new SunnyIndoorHistoricalEntry.ObservedPosture(2, 8, SunnyObservedPosture.Seated, 1)
        }, new[] { SunnyIndoorInterest.Seating });
        var reads = 0;
        var result = await bounded.RunTwoRoundsAsync(Facts, () =>
        {
            Assert.Equal(reads++, handler.Sends);
            return FakeKey;
        }, recall);

        Assert.Equal(RequestStatus.Accepted, result.Status);
        Assert.Equal(SelectionResult.StayRecorded, result.First.Session);
        Assert.Equal(selection, result.Second!.Session.ToString());
        Assert.Equal(ModelResponseStatus.Submitted, result.Second.Handoff);
        Assert.Equal(2, result.Attempts);
        Assert.Equal(2, handler.Sends);
        Assert.Collection(result.Diagnostics,
            line => Assert.Equal("revision=9 synthetic_weather=Unknown round=Open", line),
            line => Assert.StartsWith("decision=1 status=Accepted attempts=1", line),
            line => Assert.Equal("revision=10 synthetic_weather=Unknown round=HeldByStay", line),
            line => Assert.Equal("revision=11 synthetic_weather=Rain round=Open", line),
            line => Assert.StartsWith("decision=2 status=Accepted attempts=1", line),
            line => Assert.Equal("local_attempts=2", line));
        Assert.Equal(2, reads);
        Assert.Equal(1414, bodies[0].Length);
        Assert.All(bodies, body => Assert.True(SunnyG0Request.WithinRequestBudget(body.Length)));
        var firstBody = Encoding.UTF8.GetString(bodies[0]);
        var secondBody = Encoding.UTF8.GetString(bodies[1]);
        Assert.Contains("weather", firstBody);
        Assert.Contains("Rain", secondBody);
        Assert.Equal(firstBody.Replace("weather\\\":\\\"Unknown", "weather\\\":\\\"Rain"), secondBody);
        Assert.Equal(RequestStatus.AlreadyRun, (await bounded.RunTwoRoundsAsync(Facts,
            () => throw new Exception(), recall)).Status);
        Assert.Equal(RequestStatus.AlreadyRun, (await bounded.RunAsync(() => throw new Exception())).Status);
        Assert.Equal(2, handler.Sends);
    }

    [Theory]
    [InlineData("sit", "Accepted", 1)]
    [InlineData("invalid", "InvalidDecision", 1)]
    [InlineData("provider", "ProviderError", 1)]
    [InlineData("cancelled", "Cancelled", 0)]
    [InlineData("unavailable", "NoOpenRound", 0)]
    public async Task BoundedRunStopsAtFirstNonStay(string scenario, string status, int sends)
    {
        using var cancel = new CancellationTokenSource();
        if (scenario == "cancelled")
            cancel.Cancel();
        var handler = new Handler(_ => Task.FromResult(scenario switch
        {
            "sit" => Response(Reply("{\"choice\":\"q2\"}")),
            "provider" => Response("private-provider-error", HttpStatusCode.BadRequest),
            _ => Response(Reply("private-response", model: "private-model"))
        }));
        using var adapter = new SunnyG0Request(Scope, handler);
        var reads = 0;
        var result = await adapter.RunTwoRoundsAsync(scenario == "unavailable" ? Facts with { Fresh = false } : Facts,
            () => { reads++; return FakeKey; }, null, cancel.Token);

        Assert.Equal(status, result.Status.ToString());
        Assert.Equal(scenario == "sit" ? SelectionResult.PostureSelectedNotExecuted : (SelectionResult?)null,
            result.First.Session);
        Assert.Null(result.Revision10);
        Assert.Null(result.Revision11);
        Assert.Null(result.Second);
        Assert.Equal(sends, result.Attempts);
        Assert.Equal(sends, handler.Sends);
        Assert.Equal(sends, reads);
        Assert.All(result.Diagnostics, line =>
        {
            Assert.DoesNotContain("private-", line);
            Assert.DoesNotContain(FakeKey, line);
        });
    }

    [Fact]
    public async Task BoundedRunStopsAfterSecondProviderFailureWithOnlyHistoricalStay()
    {
        var sends = 0;
        var handler = new Handler(_ => Task.FromResult(++sends == 1
            ? Response(Reply(JsonSerializer.Serialize(new { choice = "q1" })))
            : Response("private-provider-error", HttpStatusCode.BadRequest)));
        using var adapter = new SunnyG0Request(Scope, handler);
        var result = await adapter.RunTwoRoundsAsync(Facts, () => FakeKey, null);

        Assert.Equal(SelectionResult.StayRecorded, result.First.Session);
        Assert.Equal(RequestStatus.ProviderError, result.Status);
        Assert.Null(result.Second!.Session);
        Assert.Null(result.Second.Intention);
        Assert.Equal(2, result.Attempts);
        Assert.Equal(2, handler.Sends);
        Assert.DoesNotContain("private-provider-error", string.Join("\n", result.Diagnostics));
        Assert.DoesNotContain(FakeKey, string.Join("\n", result.Diagnostics));
        Assert.Equal(RoundStatus.Open, adapter.Observe(Facts with { Revision = 12, Weather = SunnyWeather.Rain },
            PendingDisposition.NoUnresolvedWork).Status);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    public async Task BoundedRunPublishesNoLateDecisionAfterDeadlineOrCancellation(int attempt, bool cancel)
    {
        var reply = NewReplySource();
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = new CancellationTokenSource();
        var sends = 0;
        var handler = new Handler(_ =>
        {
            if (++sends != attempt)
                return Task.FromResult(Response(Reply("{\"choice\":\"q1\"}")));
            entered.SetResult(true);
            return reply.Task;
        });
        using var adapter = new SunnyG0Request(Scope, handler,
            cancel ? TimeSpan.FromSeconds(10) : TimeSpan.FromMilliseconds(500));
        var run = adapter.RunTwoRoundsAsync(Facts, () => FakeKey, null, cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (cancel)
            cancellation.Cancel();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(cancel ? RequestStatus.Cancelled : RequestStatus.Timeout, result.Status);
        Assert.Equal(attempt, result.Attempts);
        Assert.Equal(attempt, handler.Sends);
        Assert.Null((result.Second ?? result.First).Session);
        Assert.Equal(attempt == 2 ? SelectionResult.StayRecorded : (SelectionResult?)null, result.First.Session);
        var trace = result.Diagnostics.ToArray();
        using var late = new DelayedBody(Reply("{\"choice\":\"q2\"}"));
        reply.SetResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(late) });
        await late.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(late.Reading.Task.IsCompleted);
        Assert.Equal(trace, result.Diagnostics.ToArray());
        Assert.Equal(RoundStatus.Open, adapter.Observe(Facts with { Revision = 12, Weather = SunnyWeather.Rain },
            PendingDisposition.NoUnresolvedWork).Status);
    }

    [Fact]
    public async Task BoundedRunRejectsSecondReplyAfterAnEquivalentLabelMappingReplacesItsBatch()
    {
        SunnyG0Request? adapter = null;
        var sends = 0;
        var handler = new Handler(_ =>
        {
            if (++sends == 1)
                return Task.FromResult(Response(Reply("{\"choice\":\"q1\"}")));
            var replacement = adapter!.Observe(Facts with { Revision = 12, Weather = SunnyWeather.Rain },
                PendingDisposition.NoUnresolvedWork);
            Assert.Equal(RoundStatus.Open, replacement.Status);
            Assert.Equal(new[] { IndoorIntent.Stay, IndoorIntent.Sit },
                replacement.Batch!.Intentions.Select(offer => offer.Intent));
            return Task.FromResult(Response(Reply("{\"choice\":\"q2\"}")));
        });
        using (adapter = new SunnyG0Request(Scope, handler))
        {
            var result = await adapter.RunTwoRoundsAsync(Facts, () => FakeKey, null);
            Assert.Equal(SelectionResult.StayRecorded, result.First.Session);
            Assert.Equal(RequestStatus.SessionRejected, result.Status);
            Assert.Equal(ModelResponseStatus.Submitted, result.Second!.Handoff);
            Assert.Equal(SelectionResult.Rejected, result.Second.Session);
            Assert.Null(result.Second.Intention);
            Assert.Equal(2, result.Attempts);
            Assert.Equal(2, handler.Sends);
        }
    }

    [Theory]
    [InlineData()]
    [InlineData("--LIVE-TWO-ROUNDS")]
    [InlineData("--live-two-rounds", "extra")]
    [InlineData("--live-once")]
    public void BoundedModeRequiresExactSoleOptIn(params string[] args)
    {
        Assert.False(SunnyG0Request.IsTwoRoundMode(args));
        Assert.True(SunnyG0Request.IsTwoRoundMode(new[] { "--live-two-rounds" }));
    }

    private static SunnyIndoorRecall FeedbackRecall() => new(new SunnyIndoorHistoricalEntry[]
    {
        new SunnyIndoorHistoricalEntry.Selection(1, 7, SunnyHistoricalPostureIntention.Sit),
        new SunnyIndoorHistoricalEntry.ObservedPosture(2, 8, SunnyObservedPosture.Seated, 1)
    }, new[] { SunnyIndoorInterest.Seating });

    [Theory]
    [InlineData("q1", "Stay")]
    [InlineData("q2", "Stand")]
    public async Task FeedbackOffersVoluntarySuccessorWithSeparateRecall(string secondLabel, string intention)
    {
        var bodies = new List<byte[]>();
        Handler handler = null!;
        SunnyG0Request adapter = null!;
        handler = new Handler(_ =>
        {
            bodies.Add(handler.Body!);
            if (bodies.Count == 2)
                Assert.Equal(RoundStatus.Unavailable, adapter.Observe(Facts with { Revision = 10 },
                    PendingDisposition.NoUnresolvedWork).Status);
            return Task.FromResult(Response(Reply("{\"choice\":\"" + (bodies.Count == 1 ? "q2" : secondLabel) + "\"}")));
        });
        using (adapter = new SunnyG0Request(Scope, handler))
        {
            var world = new FeedbackWorld();
            var recall = FeedbackRecall();
            var result = await adapter.RunFeedbackAsync(world, () => FakeKey, recall);
            Assert.Equal(RequestStatus.Accepted, result.Status);
            Assert.Equal(FeedbackDisposition.Matched, result.Feedback);
            Assert.Equal(SelectionResult.PostureSelectedNotExecuted, result.First.Session);
            Assert.Equal(intention, result.Second!.Intention.ToString());
            Assert.Equal(new SyntheticSitAttempt(1, new(IndoorIntent.Sit, "synthetic-chair-b"), Scope, 9), result.Attempt);
            Assert.Equal(1, world.Attempts);
            Assert.Equal(SunnyPosture.Seated, world.Read().Facts!.Posture);
            Assert.Equal(2, handler.Sends);
            Assert.Equal(1414, bodies[0].Length);
            Assert.All(bodies, body => Assert.InRange(body.Length, 1, SunnyG0Request.MaxRequestBytes));
            using var firstProjection = ReadFeedbackProjection(bodies[0]);
            using var secondProjection = ReadFeedbackProjection(bodies[1]);
            var first = firstProjection.RootElement;
            var next = secondProjection.RootElement;
            var current = next.GetProperty("current");
            Assert.Equal("Seated", current.GetProperty("posture").GetString());
            Assert.Equal("chair-b", current.GetProperty("currentChair").GetProperty("id").GetString());
            Assert.Collection(next.GetProperty("offers").EnumerateArray(),
                offer => Assert.Equal("{\"label\":\"q1\",\"intention\":\"STAY\",\"chairId\":null}", offer.GetRawText()),
                offer => Assert.Equal("{\"label\":\"q2\",\"intention\":\"STAND\",\"chairId\":\"chair-b\"}", offer.GetRawText()));
            var history = next.GetProperty("history");
            Assert.Equal(4, history.GetArrayLength());
            Assert.Equal(first.GetProperty("history")[0].GetRawText(), history[0].GetRawText());
            Assert.Equal(first.GetProperty("history")[1].GetRawText(), history[1].GetRawText());
            Assert.Equal("{\"kind\":\"Selection\",\"sourceKey\":3,\"sourceRevision\":9,\"intention\":\"Sit\",\"disposition\":\"SelectedNotExecuted\"}",
                history[2].GetRawText());
            Assert.Equal("{\"kind\":\"ObservedPosture\",\"sourceKey\":4,\"sourceRevision\":10,\"posture\":\"Seated\",\"relatedSelectionKey\":3}",
                history[3].GetRawText());
            Assert.Equal("[\"Seating\"]", next.GetProperty("interests").GetRawText());
            Assert.Equal(2, recall.History.Count);
            Assert.Contains("episode=2 predecessor=1 revision=10 round=Open", result.Diagnostics);
            Assert.DoesNotContain(FakeKey, string.Join("\n", result.Diagnostics));
            Assert.Equal(RequestStatus.AlreadyRun, (await adapter.RunAsync(() => throw new Exception())).Status);
            Assert.Equal(RequestStatus.AlreadyRun, (await adapter.RunTwoRoundsAsync(Facts,
                () => throw new Exception(), recall)).Status);
            Assert.Equal(RequestStatus.AlreadyRun, (await adapter.RunFeedbackAsync(world,
                () => throw new Exception(), recall)).Status);
        }
    }

    [Theory]
    [InlineData("q1", "Accepted")]
    [InlineData("invalid", "InvalidDecision")]
    public async Task FeedbackFirstStayOrRejectedChoiceStops(string label, string status)
    {
        var handler = Fake(Reply("{\"choice\":\"" + label + "\"}"));
        using var adapter = new SunnyG0Request(Scope, handler);
        var world = new FeedbackWorld();
        var result = await adapter.RunFeedbackAsync(world, () => FakeKey, FeedbackRecall());
        Assert.Equal(status, result.Status.ToString());
        Assert.Equal(1, handler.Sends);
        Assert.Equal(0, world.Attempts);
        Assert.Equal(1, world.Reads);
        Assert.Null(result.Second);
    }

    [Theory]
    [InlineData("ack-only")]
    [InlineData("wrong-chair")]
    [InlineData("equal")]
    [InlineData("older")]
    [InlineData("stale")]
    [InlineData("wrong-scope")]
    [InlineData("unavailable")]
    [InlineData("unknown")]
    [InlineData("contradictory")]
    [InlineData("not-ready")]
    [InlineData("pending")]
    [InlineData("clearance-unknown")]
    [InlineData("precondition")]
    public async Task FeedbackStopsWhenEvidenceDoesNotAuthorizeContinuation(string fault)
    {
        var handler = Fake(Reply("{\"choice\":\"q2\"}"));
        using var adapter = new SunnyG0Request(Scope, handler);
        var world = new FeedbackWorld(fault);
        var result = await adapter.RunFeedbackAsync(world, () => FakeKey, FeedbackRecall());
        Assert.Equal(RequestStatus.FeedbackUnresolved, result.Status);
        Assert.Equal(fault == "precondition" ? 0 : 1, world.Attempts);
        Assert.Equal(fault == "precondition" ? null : true, result.Acknowledged);
        Assert.Equal(1, handler.Sends);
        Assert.Equal(3, result.Recall!.History.Count);
        Assert.IsType<SunnyIndoorHistoricalEntry.Selection>(result.Recall.History[2]);
        Assert.Null(result.SuccessorRound);
        Assert.Null(result.Second);
        Assert.Equal(RoundStatus.Unavailable, adapter.Observe(Facts with { Revision = 11 },
            PendingDisposition.NoUnresolvedWork).Status);
    }

    [Theory]
    [InlineData(2, 0)]
    [InlineData(3, 1)]
    public async Task FeedbackCancellationAroundEffectPreservesOnlyEstablishedFacts(int cancelRead, int attempts)
    {
        using var cancel = new CancellationTokenSource();
        var world = new FeedbackWorld(onRead: read =>
        {
            if (read == cancelRead)
                cancel.Cancel();
        });
        var handler = Fake(Reply("{\"choice\":\"q2\"}"));
        using var adapter = new SunnyG0Request(Scope, handler);
        var result = await adapter.RunFeedbackAsync(world, () => FakeKey, FeedbackRecall(), cancel.Token);
        Assert.Equal(RequestStatus.Cancelled, result.Status);
        Assert.Equal(attempts, world.Attempts);
        Assert.Equal(3 + attempts, result.Recall!.History.Count);
        Assert.Equal(1, handler.Sends);
        Assert.Null(result.SuccessorRound);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(2, false)]
    public async Task FeedbackDiscardsLateReplyAndRetainsEarlierEvidence(int delayedSend, bool cancelRequest)
    {
        using var cancellation = new CancellationTokenSource();
        var reply = NewReplySource();
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var sends = 0;
        var handler = new Handler(_ =>
        {
            if (++sends != delayedSend)
                return Task.FromResult(Response(Reply("{\"choice\":\"q2\"}")));
            entered.SetResult(true);
            return reply.Task;
        });
        using var adapter = new SunnyG0Request(Scope, handler,
            cancelRequest ? TimeSpan.FromSeconds(10) : TimeSpan.FromMilliseconds(500));
        var world = new FeedbackWorld();
        var run = adapter.RunFeedbackAsync(world, () => FakeKey, FeedbackRecall(), cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (cancelRequest)
            cancellation.Cancel();
        var result = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(cancelRequest ? RequestStatus.Cancelled : RequestStatus.Timeout, result.Status);
        Assert.Null((result.Second ?? result.First).Session);
        Assert.Equal(delayedSend == 2 ? 4 : null, result.Recall?.History.Count);

        var trace = result.Diagnostics.ToArray();
        using var late = new DelayedBody(Reply("{\"choice\":\"q2\"}"));
        reply.SetResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(late) });
        await late.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(late.Reading.Task.IsCompleted);
        Assert.Equal(trace, result.Diagnostics.ToArray());
        Assert.Equal(delayedSend - 1, world.Attempts);
        Assert.Equal(delayedSend, handler.Sends);
    }

    [Fact]
    public async Task FeedbackSecondFailureLeavesFirstEpisodeTerminal()
    {
        var sends = 0;
        var handler = new Handler(_ => Task.FromResult(++sends == 1
            ? Response(Reply("{\"choice\":\"q2\"}"))
            : Response("raw-private-error", HttpStatusCode.ServiceUnavailable)));
        using var adapter = new SunnyG0Request(Scope, handler);
        var world = new FeedbackWorld();
        var result = await adapter.RunFeedbackAsync(world, () => FakeKey, FeedbackRecall());
        Assert.Equal(RequestStatus.ProviderError, result.Status);
        Assert.Equal(FeedbackDisposition.Matched, result.Feedback);
        Assert.Equal(4, result.Recall!.History.Count);
        Assert.Equal(1, world.Attempts);
        Assert.Equal(2, handler.Sends);
        Assert.DoesNotContain("raw-private-error", string.Join("\n", result.Diagnostics));
        Assert.Equal(RoundStatus.Unavailable, adapter.Observe(Facts with { Revision = 11 },
            PendingDisposition.NoUnresolvedWork).Status);
    }

    [Theory]
    [InlineData()]
    [InlineData("--LIVE-FEEDBACK-ONCE")]
    [InlineData("--live-feedback-once", "extra")]
    [InlineData("--live-two-rounds")]
    [InlineData("--live-once")]
    public void FeedbackModeRequiresExactSoleOptIn(params string[] args)
    {
        Assert.False(SunnyG0Request.IsFeedbackMode(args));
        Assert.True(SunnyG0Request.IsFeedbackMode(new[] { "--live-feedback-once" }));
    }

    [Fact]
    public async Task EarlierModesConsumeSharedFeedbackAdmission()
    {
        foreach (var twoRounds in new[] { false, true })
        {
            var handler = Fake(Reply("{\"choice\":\"q2\"}"));
            using var adapter = new SunnyG0Request(Scope, handler);
            if (twoRounds)
                await adapter.RunTwoRoundsAsync(Facts, () => FakeKey, FeedbackRecall());
            else
            {
                adapter.Observe(Facts, PendingDisposition.NoUnresolvedWork);
                await adapter.RunAsync(() => FakeKey);
            }

            var world = new FeedbackWorld();
            var feedback = await adapter.RunFeedbackAsync(world, () => throw new Exception(), FeedbackRecall());
            Assert.Equal(RequestStatus.AlreadyRun, feedback.Status);
            Assert.Equal(0, world.Reads);
            Assert.Equal(1, handler.Sends);
        }
    }

    [Theory]
    [InlineData("111", 0, "9,11,13", "1,2", "STAY")]
    [InlineData("112", 0, "9,11,13", "1,2", "SIT")]
    [InlineData("121", 1, "9,11,12", "1,2,3,4", "STAY")]
    [InlineData("122", 1, "9,11,12", "1,2,3,4", "STAND")]
    [InlineData("211", 1, "9,10,12", "1,2,3,4", "STAY")]
    [InlineData("212", 1, "9,10,12", "1,2,3,4", "STAND")]
    [InlineData("221", 2, "9,10,11", "3,4,5,6", "STAY")]
    [InlineData("222", 2, "9,10,11", "3,4,5,6", "SIT")]
    public async Task BoundedLifeCoversEveryVoluntaryTrace(string labels, int effects, string revisions,
        string lastRecall, string finalIntention)
    {
        var bodies = new List<byte[]>();
        var world = new LifeWorld();
        var credentials = 0;
        Handler handler = null!;
        handler = new Handler(_ =>
        {
            bodies.Add(handler.Body!);
            return Task.FromResult(Response(Reply("{\"choice\":\"q" + labels[handler.Sends - 1] + "\"}")));
        });
        using var adapter = new SunnyG0Request(Scope, handler);
        var life = await adapter.RunBoundedLifeAsync(world, () =>
        {
            Assert.Equal(handler.Sends, credentials++);
            return FakeKey;
        }, FeedbackRecall());

        Assert.Equal(RequestStatus.Accepted, life.Status);
        Assert.Equal(3, handler.Sends);
        Assert.Equal(3, credentials);
        Assert.Equal(3, life.LocalAttempts);
        Assert.Equal(effects, life.SyntheticAttempts);
        Assert.Equal(5, world.Reads);
        Assert.Equal(effects, world.Attempts.Count);
        Assert.Contains(life.Diagnostics, line => line.StartsWith("decision=3 ") && line.Contains($"intention={finalIntention}"));
        Assert.StartsWith("stop=decision_limit ", life.Diagnostics.Last());
        Assert.DoesNotContain(life.Diagnostics, line => line.Contains(FakeKey) || line.Contains(Scope.LoadId!));

        var expectedRevisions = revisions.Split(',').Select(long.Parse).ToArray();
        Assert.Equal(effects, life.Diagnostics.Count(line => line.Contains(" predecessor=")));
        Assert.Equal(2 - effects, life.Diagnostics.Count(line => line.EndsWith("round=HeldByStay")));
        var episode = 1;
        var weatherChanges = 0;
        var seated = false;
        int historyCount = 2;
        for (var i = 0; i < bodies.Count; i++)
        {
            Assert.True(SunnyG0Request.WithinRequestBudget(bodies[i].Length));
            using var projection = ReadFeedbackProjection(bodies[i]);
            var root = projection.RootElement;
            var current = root.GetProperty("current");
            var offers = root.GetProperty("offers");
            Assert.Equal(seated ? "Seated" : "Standing", current.GetProperty("posture").GetString());
            Assert.Equal(new[] { "Unknown", "Rain", "Sunny" }[weatherChanges], current.GetProperty("weather").GetString());
            Assert.Equal("STAY", offers[0].GetProperty("intention").GetString());
            Assert.Equal("q1", offers[0].GetProperty("label").GetString());
            Assert.Equal(seated ? "STAND" : "SIT", offers[1].GetProperty("intention").GetString());
            Assert.Equal("q2", offers[1].GetProperty("label").GetString());
            Assert.Equal("chair-b", offers[1].GetProperty("chairId").GetString());
            Assert.Contains(life.Diagnostics, line => line.StartsWith($"episode={episode} revision={expectedRevisions[i]} ") &&
                line.EndsWith("round=Open"));

            var projected = root.GetProperty("history").EnumerateArray().ToArray();
            var expected = life.History.Take(historyCount).TakeLast(4).ToArray();
            Assert.Equal(expected.Select(entry => entry.SourceKey),
                projected.Select(entry => entry.GetProperty("sourceKey").GetInt64()));
            for (var j = 0; j < expected.Length; j++)
            {
                Assert.Equal(expected[j].SourceRevision, projected[j].GetProperty("sourceRevision").GetInt64());
                if (expected[j] is SunnyIndoorHistoricalEntry.ObservedPosture observed)
                    Assert.Equal(observed.RelatedSelectionKey, projected[j].GetProperty("relatedSelectionKey").GetInt64());
                else
                    Assert.Equal("SelectedNotExecuted", projected[j].GetProperty("disposition").GetString());
            }
            if (i == 2)
            {
                Assert.Equal(lastRecall, string.Join(",", expected.Select(entry => entry.SourceKey)));
                break;
            }

            if (labels[i] == '1')
            {
                weatherChanges++;
                continue;
            }

            var attempt = world.Attempts[episode - 1];
            Assert.Equal((episode, new IndoorIntention(seated ? IndoorIntent.Stand : IndoorIntent.Sit,
                "synthetic-chair-b"), Scope, expectedRevisions[i]), attempt);
            var selection = Assert.IsType<SunnyIndoorHistoricalEntry.Selection>(life.History[historyCount++]);
            var feedback = Assert.IsType<SunnyIndoorHistoricalEntry.ObservedPosture>(life.History[historyCount++]);
            Assert.Equal(expectedRevisions[i], selection.SourceRevision);
            Assert.Equal(expectedRevisions[i] + 1, feedback.SourceRevision);
            Assert.Equal(selection.SourceKey, feedback.RelatedSelectionKey);
            Assert.Equal(seated ? SunnyObservedPosture.Standing : SunnyObservedPosture.Seated, feedback.Posture);
            seated = !seated;
            Assert.Contains($"episode={episode + 1} predecessor={episode} revision={feedback.SourceRevision}", life.Diagnostics);
            episode++;
        }

        Assert.Equal(historyCount + (labels[2] == '2' ? 1 : 0), life.History.Count);
        Assert.Equal(Enumerable.Range(1, life.History.Count).Select(key => (long)key),
            life.History.Select(entry => entry.SourceKey));
        if (labels[2] == '2')
            Assert.Equal(expectedRevisions[2], Assert.IsType<SunnyIndoorHistoricalEntry.Selection>(life.History.Last()).SourceRevision);

        output.WriteLine($"HTTP request bytes for {labels}: {string.Join(", ", bodies.Select(body => body.Length))}");
        Assert.InRange(bodies.Sum(body => body.Length + 512), 1, 12288);
        Assert.Equal(192, handler.Sends * SunnyG0Request.MaxCompletionTokens);
        Assert.Equal(RequestStatus.AlreadyRun, (await adapter.RunAsync(() => throw new Exception())).Status);
        Assert.Equal(RequestStatus.AlreadyRun,
            (await adapter.RunFeedbackAsync(world, () => throw new Exception(), FeedbackRecall())).Status);
        Assert.Equal(RequestStatus.AlreadyRun,
            (await adapter.RunTwoRoundsAsync(Facts, () => throw new Exception(), FeedbackRecall())).Status);
        Assert.Equal(RequestStatus.AlreadyRun,
            (await adapter.RunBoundedLifeAsync(world, () => throw new Exception(), FeedbackRecall())).Status);
    }

    [Theory]
    [InlineData(1, "ack-only")]
    [InlineData(1, "wrong-chair")]
    [InlineData(1, "stale")]
    [InlineData(1, "unknown")]
    [InlineData(1, "unavailable")]
    [InlineData(1, "wrong-scope")]
    [InlineData(1, "same-revision")]
    [InlineData(1, "pending")]
    [InlineData(1, "contradictory")]
    [InlineData(2, "ack-only")]
    [InlineData(2, "wrong-chair")]
    [InlineData(2, "stale")]
    [InlineData(2, "unknown")]
    [InlineData(2, "unavailable")]
    [InlineData(2, "wrong-scope")]
    [InlineData(2, "same-revision")]
    [InlineData(2, "pending")]
    [InlineData(2, "contradictory")]
    public async Task BoundedLifeUnresolvedEffectsNeverOpenSuccessors(int faultAt, string fault)
    {
        var world = new LifeWorld(faultAt, fault);
        var handler = Fake(Reply("{\"choice\":\"q2\"}"));
        using var adapter = new SunnyG0Request(Scope, handler);
        var life = await adapter.RunBoundedLifeAsync(world, () => FakeKey, FeedbackRecall());

        Assert.Equal(RequestStatus.FeedbackUnresolved, life.Status);
        Assert.Equal(faultAt, handler.Sends);
        Assert.Equal(faultAt, life.SyntheticAttempts);
        Assert.Equal(2 * faultAt + 1, world.Reads);
        Assert.Equal(2 * faultAt + 1, life.History.Count);
        Assert.IsType<SunnyIndoorHistoricalEntry.Selection>(life.History.Last());
        Assert.Equal(faultAt - 1, life.Diagnostics.Count(line => line.Contains(" predecessor=")));
        Assert.DoesNotContain(life.Diagnostics, line => line.Contains("private-chair") || line.Contains("private-other"));
        Assert.Equal(RoundStatus.Unavailable, adapter.Observe(Facts with { Revision = 99 },
            PendingDisposition.NoUnresolvedWork).Status);
    }

    [Theory]
    [InlineData(2, 1, 0, 3)]
    [InlineData(3, 1, 1, 4)]
    [InlineData(4, 2, 1, 5)]
    [InlineData(5, 2, 2, 6)]
    public async Task BoundedLifeCancellationRetainsEstablishedFacts(int read, int sends, int attempts, int history)
    {
        using var cancellation = new CancellationTokenSource();
        var world = new LifeWorld(onRead: number =>
        {
            if (number == read)
                cancellation.Cancel();
        });
        var handler = Fake(Reply("{\"choice\":\"q2\"}"));
        using var adapter = new SunnyG0Request(Scope, handler);
        var life = await adapter.RunBoundedLifeAsync(world, () => FakeKey, FeedbackRecall(), cancellation.Token);
        Assert.Equal(RequestStatus.Cancelled, life.Status);
        Assert.Equal(sends, handler.Sends);
        Assert.Equal(attempts, life.SyntheticAttempts);
        Assert.Equal(history, life.History.Count);
        Assert.Equal(sends - 1, life.Diagnostics.Count(line => line.Contains(" predecessor=")));
    }

    [Theory]
    [InlineData(2, true)]
    [InlineData(3, true)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    public async Task BoundedLifeRejectsLateOrInvalidLaterDecisions(int failedSend, bool late)
    {
        using var cancellation = new CancellationTokenSource();
        var reply = NewReplySource();
        var sending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Handler handler = null!;
        handler = new Handler(_ =>
        {
            if (handler.Sends != failedSend)
                return Task.FromResult(Response(Reply("{\"choice\":\"q2\"}")));
            sending.SetResult(true);
            return late ? reply.Task : Task.FromResult(Response(Reply("{\"choice\":\"private-invalid-label\"}")));
        });
        var world = new LifeWorld();
        using var adapter = new SunnyG0Request(Scope, handler);
        var run = adapter.RunBoundedLifeAsync(world, () => FakeKey, FeedbackRecall(), cancellation.Token);
        Assert.Same(sending.Task, await Task.WhenAny(sending.Task, run).WaitAsync(TimeSpan.FromSeconds(10)));
        if (late)
            cancellation.Cancel();
        var life = await run;
        if (late)
            reply.SetResult(Response(Reply("{\"choice\":\"q2\"}")));
        Assert.Equal(late ? RequestStatus.Cancelled : RequestStatus.InvalidDecision, life.Status);
        Assert.Equal(failedSend, handler.Sends);
        Assert.Equal(failedSend - 1, world.Attempts.Count);
        Assert.Equal(2 * failedSend, life.History.Count);
        Assert.DoesNotContain(life.Diagnostics, line => line.Contains("private-invalid-label"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task BoundedLifeStopsOnMissingCredentialWithoutCountingDispatch(int unavailableAt)
    {
        var world = new LifeWorld();
        var handler = Fake(Reply("{\"choice\":\"q2\"}"));
        using var adapter = new SunnyG0Request(Scope, handler);
        var credentialReads = 0;
        var life = await adapter.RunBoundedLifeAsync(world,
            () => ++credentialReads == unavailableAt ? null : FakeKey, FeedbackRecall());
        Assert.Equal(RequestStatus.MissingCredential, life.Status);
        Assert.Equal(unavailableAt, credentialReads);
        Assert.Equal(unavailableAt - 1, handler.Sends);
        Assert.Equal(handler.Sends, life.LocalAttempts);
        Assert.Equal(handler.Sends, life.SyntheticAttempts);
    }

    [Fact]
    public async Task BoundedLifeRejectsResponseBoundToReplacedOffer()
    {
        SunnyG0Request? adapterForReplacement = null;
        var sends = 0;
        var handler = new Handler(_ =>
        {
            if (++sends == 1)
                return Task.FromResult(Response(Reply("{\"choice\":\"q1\"}")));

            Assert.Equal(RoundStatus.Open, adapterForReplacement!.Observe(
                Facts with { Revision = 12, Weather = SunnyWeather.Sunny }, PendingDisposition.NoUnresolvedWork).Status);
            return Task.FromResult(Response(Reply("{\"choice\":\"q2\"}")));
        });
        using var adapter = new SunnyG0Request(Scope, handler);
        adapterForReplacement = adapter;
        var world = new LifeWorld();
        var life = await adapter.RunBoundedLifeAsync(world, () => FakeKey, FeedbackRecall());
        Assert.Equal(RequestStatus.SessionRejected, life.Status);
        Assert.Equal(2, life.LocalAttempts);
        Assert.Equal(2, life.History.Count);
        Assert.Empty(world.Attempts);
    }

    [Theory]
    [InlineData("bad-weather", "q1", "NoOpenRound")]
    [InlineData("precondition", "q2", "FeedbackUnresolved")]
    [InlineData("bad-initial", "q2", "NoOpenRound")]
    public async Task BoundedLifeInvalidEvidenceStopsBeforeAnotherDispatch(string fault, string choice, string status)
    {
        var handler = Fake(Reply("{\"choice\":\"" + choice + "\"}"));
        using var adapter = new SunnyG0Request(Scope, handler);
        var world = new LifeWorld(fault: fault);
        var credentials = 0;
        var life = await adapter.RunBoundedLifeAsync(world, () => { credentials++; return FakeKey; }, FeedbackRecall());
        Assert.Equal(status, life.Status.ToString());
        Assert.Equal(fault == "bad-initial" ? 0 : 1, life.LocalAttempts);
        Assert.Equal(life.LocalAttempts, handler.Sends);
        Assert.Equal(life.LocalAttempts, credentials);
        Assert.Empty(world.Attempts);
    }

    [Theory]
    [InlineData("--live-bounded-life", true)]
    [InlineData("--LIVE-BOUNDED-LIFE", false)]
    [InlineData("--live-bounded-life ", false)]
    [InlineData("--live-once", false)]
    [InlineData("--live-two-rounds", false)]
    [InlineData("--live-feedback-once", false)]
    public void BoundedLifeRequiresExactSoleOptIn(string flag, bool valid)
    {
        Assert.Equal(valid, SunnyG0Request.IsBoundedLifeMode(new[] { flag }));
        Assert.False(SunnyG0Request.IsBoundedLifeMode(Array.Empty<string>()));
        Assert.False(SunnyG0Request.IsBoundedLifeMode(new[] { flag, "--live-once" }));
    }

    [Theory]
    [InlineData("--live-once")]
    [InlineData("--live-two-rounds")]
    [InlineData("--live-feedback-once")]
    public async Task EarlierModesConsumeSharedBoundedLifeAdmission(string mode)
    {
        var handler = Fake(Reply("{\"choice\":\"q1\"}"));
        using var adapter = new SunnyG0Request(Scope, handler);
        if (mode == "--live-once")
        {
            adapter.Observe(Facts, PendingDisposition.NoUnresolvedWork);
            await adapter.RunAsync(() => FakeKey);
        }
        else if (mode == "--live-two-rounds")
            await adapter.RunTwoRoundsAsync(Facts, () => FakeKey, FeedbackRecall());
        else
            await adapter.RunFeedbackAsync(new LifeWorld(), () => FakeKey, FeedbackRecall());

        var world = new LifeWorld();
        var life = await adapter.RunBoundedLifeAsync(world, () => throw new Exception(), FeedbackRecall());
        Assert.Equal(RequestStatus.AlreadyRun, life.Status);
        Assert.Equal(0, world.Reads);
        Assert.Equal(0, life.LocalAttempts);
    }

    private sealed class LifeWorld : SyntheticPostureWorld
    {
        private readonly int faultAt;
        private readonly string? fault;
        private readonly Action<int>? onRead;

        public LifeWorld(int faultAt = 0, string? fault = null, Action<int>? onRead = null) : base(Facts)
        {
            this.faultAt = faultAt;
            this.fault = fault;
            this.onRead = onRead;
        }

        public List<(int Id, IndoorIntention Selection, SunnyIndoorScope Scope, long Revision)> Attempts { get; } = new();
        public int Reads { get; private set; }

        public override bool AttemptSit(SyntheticSitAttempt attempt)
        {
            Attempts.Add((attempt.Id, attempt.Selection, attempt.Scope, attempt.Revision));
            return SkipEffect || base.AttemptSit(attempt);
        }

        public override bool AttemptStand(SyntheticStandAttempt attempt)
        {
            Attempts.Add((attempt.Id, attempt.Selection, attempt.Scope, attempt.Revision));
            return SkipEffect || base.AttemptStand(attempt);
        }

        private bool SkipEffect => Attempts.Count == faultAt && fault == "ack-only";

        public override SyntheticPostureSample Read()
        {
            var sample = base.Read();
            Reads++;
            onRead?.Invoke(Reads);
            if ((fault == "bad-initial" && Reads == 1) || (fault == "precondition" && Reads == 2))
                return sample with { Pending = PendingDisposition.Unknown };
            if (fault == "bad-weather" && Reads == 3)
                return sample with { Facts = sample.Facts! with { Weather = SunnyWeather.Unknown } };
            if (Attempts.Count == 0 || Attempts.Count != faultAt)
                return sample;

            var facts = sample.Facts!;
            return fault switch
            {
                "wrong-chair" => sample with { Facts = facts with { CurrentChair = new("private-chair", true) } },
                "same-revision" => sample with { Facts = facts with { Revision = facts.Revision - 1 } },
                "stale" => sample with { Facts = facts with { Fresh = false } },
                "unknown" => sample with { Facts = facts with { Posture = SunnyPosture.Unknown } },
                "unavailable" => sample with { Facts = null },
                "wrong-scope" => sample with { Facts = facts with { Scope = Scope with { LoadId = "private-other" } } },
                "pending" => sample with { Pending = PendingDisposition.Unresolved },
                "contradictory" => sample with { Facts = facts with { IsSitting = !facts.IsSitting } },
                _ => sample
            };
        }
    }

    private static JsonDocument ReadFeedbackProjection(byte[] body)
    {
        using var request = JsonDocument.Parse(body);
        return JsonDocument.Parse(request.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!);
    }

    private sealed class FeedbackWorld : SyntheticPostureWorld
    {
        private readonly string? fault;
        private readonly Action<int>? onRead;
        public int Reads { get; private set; }
        public int Attempts { get; private set; }

        public FeedbackWorld(string? fault = null, Action<int>? onRead = null) : base(Facts)
        {
            this.fault = fault;
            this.onRead = onRead;
        }

        public override bool AttemptSit(SyntheticSitAttempt attempt)
        {
            Attempts++;
            return fault == "ack-only" || base.AttemptSit(attempt);
        }

        public override SyntheticPostureSample Read()
        {
            var sample = base.Read();
            Reads++;
            onRead?.Invoke(Reads);
            if (Reads == 2 && fault == "precondition")
                return sample with { Pending = PendingDisposition.Unresolved };
            if (Attempts == 0)
                return sample;

            var facts = sample.Facts!;
            return fault switch
            {
                "wrong-chair" => sample with { Facts = facts with { CurrentChair = new("synthetic-chair-a", true) } },
                "equal" => sample with { Facts = facts with { Revision = 9 } },
                "older" => sample with { Facts = facts with { Revision = 8 } },
                "stale" => sample with { Facts = facts with { Fresh = false } },
                "wrong-scope" => sample with { Facts = facts with { Scope = Scope with { LoadId = "other" } } },
                "unavailable" => sample with { Facts = null },
                "unknown" => sample with { Facts = facts with { Posture = SunnyPosture.Unknown } },
                "contradictory" => sample with { Facts = facts with { IsSitting = false } },
                "not-ready" => sample with { Facts = facts with { InteractionReady = null } },
                "pending" => sample with { Pending = PendingDisposition.Unresolved },
                "clearance-unknown" => sample with { Pending = PendingDisposition.Unknown },
                _ => sample
            };
        }
    }

    private static void AssertTiming(RequestResult result, bool headersObserved)
    {
        Assert.True(result.Timing.ElapsedMilliseconds >= 0);
        Assert.Equal(headersObserved, result.Timing.HeadersObserved);
        Assert.EndsWith($"elapsed_ms={result.Timing.ElapsedMilliseconds} " +
            $"headers_observed={(headersObserved ? "true" : "false")}", result.Diagnostic);
    }

    private static async Task AssertNoSelectionOrRetry(SunnyG0Request adapter, Handler handler, RequestResult result)
    {
        Assert.Null(result.Handoff);
        Assert.Null(result.Session);
        Assert.Null(result.Intention);
        AssertRoundStillOpen(adapter);
        Assert.Equal(RequestStatus.AlreadyRun, (await adapter.RunAsync(() => throw new Exception())).Status);
        Assert.Equal(1, handler.Sends);
    }

    // A new observation would be unavailable after terminal SIT or held after STAY.
    private static void AssertRoundStillOpen(SunnyG0Request adapter) =>
        Assert.Equal(RoundStatus.Open, adapter.Observe(Facts with { Revision = 11 },
            PendingDisposition.NoUnresolvedWork).Status);

    private static SunnyG0Request Open(Handler handler, TimeSpan? deadline = null)
    {
        var adapter = new SunnyG0Request(Scope, handler, deadline);
        Assert.Equal(RoundStatus.Open, adapter.Observe(Facts, PendingDisposition.NoUnresolvedWork).Status);
        return adapter;
    }

    private static TaskCompletionSource<HttpResponseMessage> NewReplySource() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static string Reply(string text, string finish = "stop", string extra = "", string model = "gpt-6-luna") =>
        ReplyWithContent(JsonSerializer.Serialize(text), finish, extra, model);

    private static string ReplyWithContent(string content, string finish = "stop", string extra = "",
        string model = "gpt-6-luna") =>
        "{\"model\":" + JsonSerializer.Serialize(model) + ",\"usage\":{\"prompt_tokens\":123,\"completion_tokens\":8}," +
        "\"choices\":[{\"index\":0,\"finish_reason\":\"" + finish + "\",\"message\":{\"role\":\"assistant\",\"content\":" +
        content + extra + "}}]}";

    private static HttpResponseMessage Response(string body, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(body) };

    private static Handler Fake(string body) => new(_ => Task.FromResult(Response(body)));

    private sealed class Handler : HttpMessageHandler
    {
        private readonly Func<CancellationToken, Task<HttpResponseMessage>> respond;

        public Handler(Func<CancellationToken, Task<HttpResponseMessage>> respond) => this.respond = respond;

        public int Sends { get; private set; }
        public byte[]? Body { get; private set; }
        public string? Method { get; private set; }
        public string? Uri { get; private set; }
        public string? Authorization { get; private set; }
        public string? MediaType { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            Sends++;
            Method = request.Method.Method;
            Uri = request.RequestUri?.AbsoluteUri;
            Authorization = request.Headers.Authorization?.ToString();
            MediaType = request.Content!.Headers.ContentType?.MediaType;
            Body = await request.Content.ReadAsByteArrayAsync(stop);
            return await respond(stop);
        }
    }

    private sealed class DelayedBody : MemoryStream
    {
        public DelayedBody(string body) : base(System.Text.Encoding.UTF8.GetBytes(body)) { }

        public TaskCompletionSource<bool> Reading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Reading.TrySetResult(true);
            await Release.Task;
            return await base.ReadAsync(buffer, CancellationToken.None);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            Disposed.TrySetResult(true);
        }
    }
}
