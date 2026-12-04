using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClaudeTokenTracker.Api.Services;

/// <summary>SQL Server datetime2 comes back as Kind=Unspecified; all stored times are UTC,
/// so write them with a trailing "Z" for the browser to convert to local time.</summary>
public class UtcDateTimeConverter : JsonConverter<DateTime>
{
    public override DateTime Read(ref Utf8JsonReader reader, Type t, JsonSerializerOptions o) =>
        reader.GetDateTime().ToUniversalTime();

    public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions o) =>
        writer.WriteStringValue(DateTime.SpecifyKind(value, DateTimeKind.Utc));
}
