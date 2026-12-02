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

namespace StardewMCP.Tests;

public sealed class SunnyG0RequestTests
{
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
