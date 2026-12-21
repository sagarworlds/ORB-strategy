using System.Text.Json;
using System.Text.Json.Serialization;
using OrbBot.Core.Domain;
using OrbBot.Core.Settings;

namespace OrbBot.Application.Live;

/// <summary>A trade was opened. Enough to rebuild the trade after a restart.</summary>
/// <param name="Signal">The signal.</param>
/// <param name="Lots">Lots.</param>
/// <param name="Mode">The exit mode.</param>
public sealed record TradeOpenedPayload(Signal Signal, int Lots, ExitMode Mode);

/// <summary>An exit was recorded.</summary>
/// <param name="Fill">The exit.</param>
/// <param name="OptionLtp">The option's price at that moment, when known.</param>
public sealed record ExitRecordedPayload(ExitFill Fill, decimal? OptionLtp);

/// <summary>The stop moved.</summary>
/// <param name="From">Old stop.</param>
/// <param name="To">New stop.</param>
/// <param name="Trigger">The target that moved it.</param>
public sealed record StopMovedPayload(decimal From, decimal To, ExitReason Trigger);

/// <summary>The range was fixed.</summary>
/// <param name="Underlying">The underlying.</param>
/// <param name="Range">The range.</param>
public sealed record RangePayload(Underlying Underlying, OpeningRange Range);

/// <summary>JSON used for journal payloads: enums as names so rows stay readable.</summary>
public static class JournalJson
{
    private static readonly JsonSerializerOptions Options = new() { Converters = { new JsonStringEnumConverter() } };

    /// <summary>Serializes a payload.</summary>
    /// <param name="value">The payload.</param>
    /// <returns>JSON text.</returns>
    public static string Serialize(object value) => JsonSerializer.Serialize(value, value.GetType(), Options);

    /// <summary>Reads a payload.</summary>
    /// <typeparam name="T">The payload type.</typeparam>
    /// <param name="json">The JSON.</param>
    /// <returns>The payload.</returns>
    /// <exception cref="JsonException">The text is not a valid payload.</exception>
    public static T Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options) ?? throw new JsonException("Payload was null.");
}
