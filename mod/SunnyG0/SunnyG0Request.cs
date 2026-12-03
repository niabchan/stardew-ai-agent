using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using StardewMCP.Agent;

namespace SunnyG0;

internal enum RequestStatus
{
    Offline, InvalidArguments, NoOpenRound, InvalidProjection, RequestTooLarge, MissingCredential,
    AlreadyRun, Cancelled, Timeout, TransportFailure, ProviderError, ResponseTooLarge,
    InvalidEnvelope, Refused, Incomplete, UnexpectedTool, InvalidDecision, SessionRejected, Accepted, FeedbackUnresolved
}

internal readonly record struct AttemptTiming(TimeSpan Elapsed, bool HeadersObserved)
{
    public long ElapsedMilliseconds => Elapsed.Ticks / TimeSpan.TicksPerMillisecond;
}

internal sealed record RequestResult(
    RequestStatus Status, int Attempts = 0, ModelResponseStatus? Handoff = null,
    SelectionResult? Session = null, IndoorIntent? Intention = null,
    string? Model = null, int? PromptTokens = null, int? CompletionTokens = null,
    AttemptTiming Timing = default)
{
    public string Diagnostic =>
        $"status={Status} attempts={Attempts} handoff={Handoff?.ToString() ?? "unknown"} " +
        $"session={Session?.ToString() ?? "unknown"} intention={Intention?.ToString().ToUpperInvariant() ?? "unknown"} " +
        $"model={Model ?? "unknown"} prompt_tokens={PromptTokens?.ToString() ?? "unknown"} " +
        $"completion_tokens={CompletionTokens?.ToString() ?? "unknown"} " +
        $"elapsed_ms={Timing.ElapsedMilliseconds} headers_observed={(Timing.HeadersObserved ? "true" : "false")}";
}

internal sealed record TwoRoundResult(
    RequestResult First, RoundStatus? Revision9 = null, RoundStatus? Revision10 = null,
    RoundStatus? Revision11 = null, RequestResult? Second = null)
{
    public RequestStatus Status => (Second ?? First).Status;
    public int Attempts => First.Attempts + (Second?.Attempts ?? 0);

    public IEnumerable<string> Diagnostics
    {
        get
        {
            if (Revision9 is { } first)
                yield return $"revision=9 synthetic_weather=Unknown round={first}";
            yield return $"decision=1 {First.Diagnostic}";
            if (Revision10 is { } held)
                yield return $"revision=10 synthetic_weather=Unknown round={held}";
            if (Revision11 is { } reopened)
                yield return $"revision=11 synthetic_weather=Rain round={reopened}";
            if (Second is { } second)
                yield return $"decision=2 {second.Diagnostic}";
            yield return $"local_attempts={Attempts}";
        }
    }
}

internal sealed partial class SunnyG0Request : IDisposable
{
    internal const int MaxRequestBytes = 2048;
    internal const int EstimatedInputTokenBudget = 4096;
    internal const int MaxResponseBytes = 16 * 1024;
    internal const int MaxCompletionTokens = 64;
    private static readonly JsonSerializerOptions RequestJson = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    internal const string Model = "gpt-6-luna";
    private const string Instructions =
        "Choose one offered intention for Sunny. STAY means choosing to remain as you are and is equally valid. " +
        "Interests are optional. History describes earlier information. A selection and a separate posture " +
        "observation do not establish causation. Use the current observation for current posture. Your reply " +
        "expresses an intention only. Do not use tools or request execution. Reply with one JSON object containing " +
        "exactly one property named \"choice\" whose value is the exact offered label. Include no other text.";

    private readonly object sessionLock = new();
    private readonly SunnyIndoorDecisionSession session;
    private readonly HttpClient client;
    internal TimeSpan Deadline { get; }
    private bool started;

    public SunnyG0Request(SunnyIndoorScope scope, HttpMessageHandler handler, TimeSpan? deadline = null)
    {
        session = new(scope);
        client = new(handler) { Timeout = Timeout.InfiniteTimeSpan };
        Deadline = deadline ?? TimeSpan.FromSeconds(120);
    }

    // Entry-point gate. The live composition, including its credential callback, stays lazy.
    public static Task<RequestResult> RunEntryAsync(string[] args, Func<Task<RequestResult>> live)
    {
        if (args.Length == 0)
            return Task.FromResult(new RequestResult(RequestStatus.Offline));
        if (args.Length != 1 || !string.Equals(args[0], "--live-once", StringComparison.Ordinal))
            return Task.FromResult(new RequestResult(RequestStatus.InvalidArguments));
        return live();
    }

    public IndoorRound Observe(SunnyIndoorFacts facts, PendingDisposition pending)
    {
        lock (sessionLock)
            return session.Observe(facts, pending);
    }

    public async Task<RequestResult> RunAsync(
        Func<string?> readCredential, SunnyIndoorRecall? recall = null, CancellationToken cancellation = default)
    {
        SunnyIndoorModelResponseHandoff? handoff;
        lock (sessionLock)
        {
            if (started)
                return new(RequestStatus.AlreadyRun);
            started = true;
            handoff = SunnyIndoorModelResponseHandoff.TryCreate(session, recall);
        }

        return await SendAsync(handoff, readCredential, cancellation).ConfigureAwait(false);
    }

    internal async Task<TwoRoundResult> RunTwoRoundsAsync(
        SunnyIndoorFacts initial, Func<string?> readCredential, SunnyIndoorRecall? recall,
        CancellationToken cancellation = default)
    {
        initial = initial with { Revision = 9, Weather = SunnyWeather.Unknown };
        RoundStatus firstRound;
        SunnyIndoorModelResponseHandoff? firstHandoff;
        lock (sessionLock)
        {
            if (started)
                return new(new(RequestStatus.AlreadyRun));
            started = true;
            firstRound = session.Observe(initial, PendingDisposition.NoUnresolvedWork).Status;
            firstHandoff = SunnyIndoorModelResponseHandoff.TryCreate(session, recall);
        }

        var first = await SendAsync(firstHandoff, readCredential, cancellation).ConfigureAwait(false);
        if (first.Session != SelectionResult.StayRecorded)
            return new(first, firstRound);
        if (cancellation.IsCancellationRequested)
            return new(first, firstRound, Second: new(RequestStatus.Cancelled));

        RoundStatus held;
        RoundStatus reopened;
        SunnyIndoorModelResponseHandoff? secondHandoff;
        lock (sessionLock)
        {
            held = session.Observe(initial with { Revision = 10 }, PendingDisposition.NoUnresolvedWork).Status;
            if (held != RoundStatus.HeldByStay)
                return new(first, firstRound, held, Second: new(RequestStatus.NoOpenRound));

            // The caller supplies Rain and pending disposition independently of the model reply.
            reopened = session.Observe(initial with { Revision = 11, Weather = SunnyWeather.Rain },
                PendingDisposition.NoUnresolvedWork).Status;
            secondHandoff = SunnyIndoorModelResponseHandoff.TryCreate(session, recall);
        }

        var second = await SendAsync(secondHandoff, readCredential, cancellation).ConfigureAwait(false);
        return new(first, firstRound, held, reopened, second);
    }

    internal static bool IsTwoRoundMode(string[] args) =>
        args.Length == 1 && string.Equals(args[0], "--live-two-rounds", StringComparison.Ordinal);

    private async Task<RequestResult> SendAsync(SunnyIndoorModelResponseHandoff? handoff,
        Func<string?> readCredential, CancellationToken cancellation)
    {
        if (handoff is null)
            return new(RequestStatus.NoOpenRound);
        byte[] body;
        try
        {
            body = BuildBody(handoff.View);
        }
        catch (ArgumentException)
        {
            return new(RequestStatus.InvalidProjection);
        }

        if (!WithinRequestBudget(body.Length))
            return new(RequestStatus.RequestTooLarge);
        if (cancellation.IsCancellationRequested)
            return new(RequestStatus.Cancelled);

        var credential = readCredential();
        if (string.IsNullOrWhiteSpace(credential) || credential.Any(c => c <= ' ' || c > '~'))
            return new(RequestStatus.MissingCredential);

        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/chat/completions");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential);
        request.Content = new ByteArrayContent(body);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");

        using var timeout = new CancellationTokenSource(Deadline);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation, timeout.Token);
        var observation = new AttemptObservation();
        if (cancellation.IsCancellationRequested)
            return new(RequestStatus.Cancelled);
        if (timeout.IsCancellationRequested)
            return new(RequestStatus.Timeout);

        // The only local send attempt. The HTTP task has no session access.
        Envelope envelope;
        try
        {
            envelope = await ReadEnvelopeAsync(request, stop.Token, observation).WaitAsync(stop.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            envelope = new(RequestStatus.TransportFailure);
        }

        lock (sessionLock)
        {
            var timing = observation.Finish();
            if (cancellation.IsCancellationRequested)
                return new(RequestStatus.Cancelled, 1, Timing: timing);
            if (timeout.IsCancellationRequested || timing.Elapsed >= Deadline)
                return new(RequestStatus.Timeout, 1, Timing: timing);

            if (envelope.Failure is { } failure)
                return new(failure, 1, Model: envelope.Model, PromptTokens: envelope.PromptTokens,
                    CompletionTokens: envelope.CompletionTokens, Timing: timing);

            // This check-and-submit path is the only publication point for the reply.
            var result = handoff.Complete(envelope.Content);
            var status = result.Selection switch
            {
                SelectionResult.StayRecorded or SelectionResult.PostureSelectedNotExecuted => RequestStatus.Accepted,
                SelectionResult.Rejected => RequestStatus.SessionRejected,
                _ => RequestStatus.InvalidDecision
            };
            var intention = result.Selection switch
            {
                SelectionResult.StayRecorded => IndoorIntent.Stay,
                SelectionResult.PostureSelectedNotExecuted => handoff.View.Offers[1].Intention.Intent,
                _ => (IndoorIntent?)null
            };
            return new(status, 1, result.Status, result.Selection, intention,
                envelope.Model, envelope.PromptTokens, envelope.CompletionTokens, timing);
        }
    }

    // A deliberately conservative planning estimate for the ASCII JSON request, with
    // extra room for chat framing. Provider token counts and charges remain estimates.
    internal static bool WithinRequestBudget(int length) =>
        length >= 0 && length <= MaxRequestBytes && length + 512 <= EstimatedInputTokenBudget;

    internal static byte[] BuildBody(SunnyIndoorModelResponseView view)
    {
        var current = view.Current.ChoiceFacts;
        if (view.Offers.Count is < 1 or > 2 || view.History.Count > 4 || view.Interests.Count > 2)
            throw InvalidProjection();

        var projection = JsonSerializer.Serialize(new
        {
            synthetic = true,
            current = new
            {
                readiness = EnumName(current.Readiness),
                posture = EnumName(current.Posture),
                currentChair = new { id = ChairAlias(current.CurrentChair.Id), present = current.CurrentChair.Present },
                candidateChairId = ChairAlias(current.CandidateChairId),
                candidateChair = new { available = current.CandidateChair.Available, reachable = current.CandidateChair.Reachable },
                weather = EnumName(current.Weather),
                tvAvailability = EnumName(current.TvAvailability)
            },
            offers = view.Offers.Select((offer, index) => new
            {
                label = offer.Label == (index == 0 ? "q1" : "q2") ? offer.Label : throw InvalidProjection(),
                intention = EnumName(offer.Intention.Intent).ToUpperInvariant(),
                chairId = ChairAlias(offer.Intention.ChairId)
            }).ToArray(),
            history = view.History.Select(ProjectHistory).ToArray(),
            interests = view.Interests.Select(EnumName).ToArray()
        });

        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            model = Model,
            messages = new[]
            {
                new { role = "system", content = Instructions },
                new { role = "user", content = projection }
            },
            n = 1,
            stream = false,
            store = false,
            service_tier = "default",
            reasoning_effort = "none",
            max_completion_tokens = MaxCompletionTokens
        }, RequestJson);
    }

    private static object ProjectHistory(SunnyIndoorHistoricalEntry entry)
    {
        if (entry is null)
            throw InvalidProjection();
        var sourceKey = SyntheticNumber(entry.SourceKey);
        var sourceRevision = SyntheticNumber(entry.SourceRevision);
        return entry switch
        {
            SunnyIndoorHistoricalEntry.Observation value => new
            {
                kind = "Observation", sourceKey, sourceRevision, weather = EnumName(value.Weather),
                posture = EnumName(value.Posture), farmDay = SyntheticNumber(value.FarmDay)
            },
            SunnyIndoorHistoricalEntry.Selection value => new
            {
                kind = "Selection", sourceKey, sourceRevision, intention = EnumName(value.Intention),
                disposition = EnumName(value.Disposition)
            },
            SunnyIndoorHistoricalEntry.ObservedPosture value => new
            {
                kind = "ObservedPosture", sourceKey, sourceRevision, posture = EnumName(value.Posture),
                relatedSelectionKey = SyntheticNumber(value.RelatedSelectionKey)
            },
            _ => throw InvalidProjection()
        };
    }

    private static long? SyntheticNumber(long? value) =>
        value is null or >= 0 and <= 9999 ? value : throw InvalidProjection();

    private static string EnumName<T>(T value) where T : struct, Enum =>
        Enum.GetName(typeof(T), value) ?? throw InvalidProjection();

    private static string? ChairAlias(string? id) => id switch
    {
        null => null,
        "synthetic-chair-a" => "chair-a",
        "synthetic-chair-b" => "chair-b",
        _ => throw InvalidProjection()
    };

    private static ArgumentException InvalidProjection() => new("Invalid synthetic projection.");

    private sealed record Envelope(RequestStatus? Failure, string? Content = null,
        string? Model = null, int? PromptTokens = null, int? CompletionTokens = null);

    private sealed class AttemptObservation
    {
        private readonly object gate = new();
        private readonly Stopwatch elapsed = Stopwatch.StartNew();
        private bool headersObserved;
        private bool finished;

        public void ObserveHeaders()
        {
            lock (gate)
            {
                if (!finished)
                    headersObserved = true;
            }
        }

        public AttemptTiming Finish()
        {
            lock (gate)
            {
                finished = true;
                elapsed.Stop();
                return new(elapsed.Elapsed, headersObserved);
            }
        }
    }

    private async Task<Envelope> ReadEnvelopeAsync(
        HttpRequestMessage request, CancellationToken stop, AttemptObservation observation)
    {
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop)
                .ConfigureAwait(false);
            observation.ObserveHeaders();
            stop.ThrowIfCancellationRequested();
            if (!response.IsSuccessStatusCode)
                return new(RequestStatus.ProviderError);
            if (response.Content.Headers.ContentEncoding.Count != 0)
                return new(RequestStatus.InvalidEnvelope);

            // Read one extra byte to distinguish an exact fit from a truncated prefix.
            var bytes = new byte[MaxResponseBytes + 1];
            using var stream = await response.Content.ReadAsStreamAsync(stop).ConfigureAwait(false);
            var length = 0;
            while (length < bytes.Length)
            {
                var read = await stream.ReadAsync(bytes.AsMemory(length), stop).ConfigureAwait(false);
                stop.ThrowIfCancellationRequested();
                if (read == 0)
                    return ParseEnvelope(bytes.AsMemory(0, length));
                length += read;
            }
            return new(RequestStatus.ResponseTooLarge);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
        {
            return new(RequestStatus.TransportFailure);
        }
    }

    private static Envelope ParseEnvelope(ReadOnlyMemory<byte> bytes)
    {
        try
        {
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 12 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !UniqueKeys(root))
                return new(RequestStatus.InvalidEnvelope);

            var model = SafeModel(StringProperty(root, "model"));
            JsonElement usage = root.TryGetProperty("usage", out var suppliedUsage) ? suppliedUsage : default;
            Envelope Result(RequestStatus? status, string? content = null) =>
                new(status, content, model, TokenCount(usage, "prompt_tokens"), TokenCount(usage, "completion_tokens"));

            if (NonNull(root, "error"))
                return Result(RequestStatus.ProviderError);
            if (root.EnumerateObject().Any(property => property.Name is not
                ("id" or "object" or "created" or "model" or "choices" or "usage" or "service_tier" or "system_fingerprint" or "error")))
                return Result(RequestStatus.InvalidEnvelope);
            if (!root.TryGetProperty("choices", out var choices) ||
                choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() != 1)
                return Result(RequestStatus.InvalidEnvelope);

            var choice = choices[0];
            if (choice.ValueKind != JsonValueKind.Object || TokenCount(choice, "index") != 0 ||
                !choice.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object ||
                StringProperty(message, "role") != "assistant")
                return Result(RequestStatus.InvalidEnvelope);

            var finish = StringProperty(choice, "finish_reason");
            if (finish is "tool_calls" or "function_call" || message.TryGetProperty("function_call", out _) ||
                HasToolCalls(message))
                return Result(RequestStatus.UnexpectedTool);
            if (finish == "content_filter" || NonNull(message, "refusal"))
                return Result(RequestStatus.Refused);
            if (finish != "stop")
                return Result(RequestStatus.Incomplete);
            if (choice.EnumerateObject().Any(property => property.Name is not ("index" or "finish_reason" or "message" or "logprobs")) ||
                message.EnumerateObject().Any(property => property.Name is not ("role" or "content" or "refusal" or "tool_calls")
                    && !(property.Name == "annotations" && IsEmptyArray(property.Value))))
                return Result(RequestStatus.InvalidEnvelope);

            var text = StringProperty(message, "content");
            return text is null ? Result(RequestStatus.InvalidEnvelope) : Result(null, text);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
        {
            return new(RequestStatus.InvalidEnvelope);
        }
    }

    private static bool UniqueKeys(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array)
            return value.EnumerateArray().All(UniqueKeys);
        if (value.ValueKind != JsonValueKind.Object)
            return true;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        return value.EnumerateObject().All(property => seen.Add(property.Name) && UniqueKeys(property.Value));
    }

    private static bool HasToolCalls(JsonElement message) =>
        message.TryGetProperty("tool_calls", out var calls) &&
        calls.ValueKind != JsonValueKind.Null && !IsEmptyArray(calls);

    private static bool IsEmptyArray(JsonElement value) =>
        value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 0;

    private static bool NonNull(JsonElement value, string property) =>
        value.TryGetProperty(property, out var field) && field.ValueKind != JsonValueKind.Null;

    private static string? StringProperty(JsonElement value, string property) =>
        value.TryGetProperty(property, out var field) && field.ValueKind == JsonValueKind.String
            ? field.GetString() : null;

    private static int? TokenCount(JsonElement value, string property) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property, out var field) &&
        field.ValueKind == JsonValueKind.Number && field.TryGetInt32(out var count) && count >= 0 ? count : null;

    // Diagnostics accept the known model ID or a date-qualified snapshot of that ID.
    private static string? SafeModel(string? value) =>
        value == Model || (value is not null && value.Length == Model.Length + 11 &&
            value.StartsWith(Model + "-", StringComparison.Ordinal) &&
            DateTime.TryParseExact(value.Substring(Model.Length + 1), "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _))
            ? value : null;

    public void Dispose() => client.Dispose();
}
