using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace StardewMCP.Agent;

internal enum ModelResponseStatus { AlreadyAttempted, Absent, Oversized, MalformedJson, InvalidChoice, Submitted }

internal readonly record struct ModelResponseResult(ModelResponseStatus Status, SelectionResult? Selection = null);

internal sealed record SunnyIndoorModelResponseView(
    SunnyIndoorCurrentView Current,
    IReadOnlyList<(string Label, IndoorIntention Intention)> Offers,
    IReadOnlyList<SunnyIndoorHistoricalEntry> History,
    IReadOnlyList<SunnyIndoorInterest> Interests);

/// <summary>
/// Binds one response attempt to the original open round. The caller must pair
/// the response with the handoff that supplied its labels, serialize creation and
/// completion with session operations, and avoid creating a replacement to retry.
/// </summary>
internal sealed class SunnyIndoorModelResponseHandoff
{
    private const int MaxResponseLength = 256;
    private const int MaxJsonDepth = 2;

    private readonly SunnyIndoorDecisionSession originSession;
    private readonly SunnyIndoorDecisionContext originalContext;
    private bool attempted;

    private SunnyIndoorModelResponseHandoff(SunnyIndoorDecisionSession session, SunnyIndoorDecisionContext context)
    {
        originSession = session;
        originalContext = context;
        var view = context.View;
        var offers = view.Offers.Select((intention, index) =>
            (Label: "q" + (index + 1).ToString(CultureInfo.InvariantCulture), Intention: intention)).ToArray();
        View = new(view.Current, Array.AsReadOnly(offers), view.History, view.Interests);
    }

    public SunnyIndoorModelResponseView View { get; }

    public static SunnyIndoorModelResponseHandoff? TryCreate(SunnyIndoorDecisionSession session, SunnyIndoorRecall? recall = null)
        => SunnyIndoorDecisionContext.TryCreate(session, recall) is { } context ? new(session, context) : null;

    public ModelResponseResult Complete(string? response)
    {
        if (attempted)
            return new(ModelResponseStatus.AlreadyAttempted);
        attempted = true;

        if (response is null)
            return new(ModelResponseStatus.Absent);
        if (response.Length > MaxResponseLength)
            return new(ModelResponseStatus.Oversized);
        if (response.All(c => c is ' ' or '\t' or '\r' or '\n'))
            return new(ModelResponseStatus.Absent);

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(response, new JsonDocumentOptions { MaxDepth = MaxJsonDepth });
        }
        catch (JsonException)
        {
            return new(ModelResponseStatus.MalformedJson);
        }
        catch (ArgumentException ex) when (ex.InnerException is EncoderFallbackException)
        {
            return new(ModelResponseStatus.MalformedJson);
        }

        string? label;
        using (document)
            label = ReadLabel(document.RootElement);

        foreach (var offer in View.Offers)
        {
            if (string.Equals(offer.Label, label, StringComparison.Ordinal))
                return new(ModelResponseStatus.Submitted, originalContext.SubmitScripted(originSession, offer.Intention));
        }

        return new(ModelResponseStatus.InvalidChoice);
    }

    private static string? ReadLabel(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            return null;

        var properties = root.EnumerateObject();
        if (!properties.MoveNext())
            return null;
        var property = properties.Current;
        if (properties.MoveNext() || property.Value.ValueKind != JsonValueKind.String)
            return null;

        try
        {
            return property.NameEquals("choice") ? property.Value.GetString() : null;
        }
        catch (InvalidOperationException)
        {
            // JsonDocument can parse an escaped unpaired surrogate but cannot decode it.
            return null;
        }
    }
}
