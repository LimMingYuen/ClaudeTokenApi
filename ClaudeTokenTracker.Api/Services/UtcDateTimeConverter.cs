using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClaudeTokenTracker.Api.Services;

/// <summary>The converter that writes every <see cref="DateTime"/> as UTC.</summary>
public class UtcDateTimeConverter : JsonConverter<DateTime>
{
    /// <inheritdoc />
    public override DateTime Read(ref Utf8JsonReader reader, Type t, JsonSerializerOptions o) =>
        reader.GetDateTime().ToUniversalTime();

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions o) =>
        writer.WriteStringValue(DateTime.SpecifyKind(value, DateTimeKind.Utc));
}
