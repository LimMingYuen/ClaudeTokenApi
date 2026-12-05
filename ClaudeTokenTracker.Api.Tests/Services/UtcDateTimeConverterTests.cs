using System.Text.Json;
using ClaudeTokenTracker.Api.Services;

namespace ClaudeTokenTracker.Api.Tests.Services;

/// <summary>Covers <see cref="UtcDateTimeConverter"/>.</summary>
public class UtcDateTimeConverterTests
{
    private static readonly JsonSerializerOptions Options = new() { Converters = { new UtcDateTimeConverter() } };

    [Fact]
    public void Writes_an_unspecified_time_with_a_utc_marker()
    {
        var json = JsonSerializer.Serialize(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Unspecified), Options);

        Assert.Equal("\"2026-01-02T03:04:05Z\"", json);
    }

    [Fact]
    public void Reads_a_time_with_an_offset_as_utc()
    {
        var value = JsonSerializer.Deserialize<DateTime>("\"2026-01-02T05:04:05+02:00\"", Options);

        Assert.Equal(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), value);
        Assert.Equal(DateTimeKind.Utc, value.Kind);
    }
}
