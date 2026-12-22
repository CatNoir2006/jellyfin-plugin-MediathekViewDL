using System;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MediathekView.Api.Converters;

/// <summary>
/// Reads a number that the API may also send as text, and leaves 0 if there is none.
/// </summary>
/// <remarks>
/// Livestreams, for example, can have an empty text as duration. A single one of them made the whole
/// response unreadable.
/// </remarks>
public sealed class LenientInt32Converter : JsonConverter<int>
{
    /// <inheritdoc />
    public override bool HandleNull => true;

    /// <inheritdoc />
    public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Number:
                return reader.TryGetInt32(out var number) ? number : 0;
            case JsonTokenType.String:
                return int.TryParse(reader.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
            case JsonTokenType.Null:
                return 0;
            default:
                throw new JsonException($"Expected a number, but found {reader.TokenType}.");
        }
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteNumberValue(value);
    }
}
