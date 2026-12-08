using System.Text;
using ClaudeTokenTracker.Api.Services;

namespace ClaudeTokenTracker.Api.Tests.Services;

/// <summary>Covers <see cref="TranscriptParser"/>.</summary>
public class TranscriptParserTests
{
    private static readonly string ProjectFile =
        Path.Combine(Path.GetTempPath(), ".claude", "projects", "C--src-app", "sub", "abc.jsonl");

    [Fact]
    public void Reads_every_field_of_an_assistant_line()
    {
        var msg = TranscriptParser.Parse(Bytes("""
            {"type":"assistant","requestId":"req_1","sessionId":"s-1","cwd":"C:\\src\\app",
             "timestamp":"2026-03-04T10:20:30+02:00","isSidechain":true,
             "message":{"id":"msg_1","model":"claude-opus-5-5",
              "usage":{"input_tokens":10,"output_tokens":20,"cache_creation_input_tokens":30,"cache_read_input_tokens":40}}}
            """), ProjectFile);

        Assert.NotNull(msg);
        Assert.Equal("msg_1:req_1", msg.MessageKey);
        Assert.Equal("s-1", msg.SessionId);
        Assert.Equal("C--src-app", msg.Project);
        Assert.Equal(@"C:\src\app", msg.Cwd);
        Assert.Equal(new DateTime(2026, 3, 4, 8, 20, 30, DateTimeKind.Utc), msg.Timestamp);
        Assert.Equal(DateTimeKind.Utc, msg.Timestamp.Kind);
        Assert.Equal("claude-opus-5-5", msg.Model);
        Assert.Equal(10, msg.InputTokens);
        Assert.Equal(20, msg.OutputTokens);
        Assert.Equal(30, msg.CacheCreationTokens);
        Assert.Equal(40, msg.CacheReadTokens);
        Assert.True(msg.IsSidechain);
    }

    [Fact]
    public void Reads_the_cache_write_duration_web_searches_and_speed()
    {
        var msg = TranscriptParser.Parse(Bytes("""
            {"type":"assistant","message":{"id":"m","model":"claude-opus-5-5","usage":{"cache_creation_input_tokens":30,
             "cache_creation":{"ephemeral_5m_input_tokens":10,"ephemeral_1h_input_tokens":20},
             "server_tool_use":{"web_search_requests":3},"speed":"fast"}}}
            """), ProjectFile);

        Assert.NotNull(msg);
        Assert.Equal(30, msg.CacheCreationTokens);
        Assert.Equal(20, msg.CacheWrite1hTokens);
        Assert.Equal(3, msg.WebSearchRequests);
        Assert.True(msg.IsFast);
    }

    [Fact]
    public void Counts_every_cache_write_as_1_hour_when_the_split_is_missing()
    {
        var msg = TranscriptParser.Parse(
            Bytes("""{"type":"assistant","message":{"id":"m","usage":{"cache_creation_input_tokens":30,"speed":"standard"}}}"""),
            ProjectFile);

        Assert.Equal(30, msg?.CacheWrite1hTokens);
        Assert.False(msg?.IsFast);
    }

    [Fact]
    public void Falls_back_to_file_name_and_zero_tokens_when_fields_are_missing()
    {
        var msg = TranscriptParser.Parse(
            Bytes("""{"type":"assistant","timestamp":"2026-01-01T00:00:00Z","message":{"id":"msg_2","usage":{}}}"""),
            ProjectFile);

        Assert.NotNull(msg);
        Assert.Equal("msg_2:", msg.MessageKey);
        Assert.Equal("abc", msg.SessionId);
        Assert.Null(msg.Cwd);
        Assert.Null(msg.Model);
        Assert.Equal(0, msg.InputTokens + msg.OutputTokens + msg.CacheCreationTokens + msg.CacheReadTokens);
        Assert.False(msg.IsSidechain);
    }

    [Fact]
    public void Uses_the_file_write_time_when_the_line_has_no_timestamp()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ctt-{Guid.NewGuid():N}.jsonl");
        File.WriteAllText(path, "");
        var written = new DateTime(2025, 6, 7, 8, 9, 10, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, written);
        try
        {
            var msg = TranscriptParser.Parse(Bytes("""{"type":"assistant","message":{"id":"m","usage":{}}}"""), path);

            Assert.Equal(written, msg?.Timestamp);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Cuts_a_long_message_key_to_the_column_length()
    {
        var id = new string('x', 300);

        var msg = TranscriptParser.Parse(Bytes("""{"type":"assistant","message":{"id":""" + $"\"{id}\"" + ""","usage":{}}}"""), ProjectFile);

        Assert.Equal(new string('x', 200), msg?.MessageKey);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""["assistant"]""")]
    [InlineData("""{"type":"user","message":{"id":"m","usage":{}}}""")]
    [InlineData("""{"type":"assistant","message":{"id":"m"}}""")]
    [InlineData("""{"type":"assistant","message":{"usage":{}}}""")]
    [InlineData("""{"type":"assistant","message":{"id":"","usage":{}}}""")]
    [InlineData("""{"type":"assistant","message":"text"}""")]
    public void Skips_lines_that_are_not_assistant_usage(string line)
    {
        Assert.Null(TranscriptParser.Parse(Bytes(line), ProjectFile));
    }

    /// <summary>Returns the UTF-8 bytes of a transcript line with its line breaks removed.</summary>
    private static byte[] Bytes(string line) => Encoding.UTF8.GetBytes(line.ReplaceLineEndings(""));
}
