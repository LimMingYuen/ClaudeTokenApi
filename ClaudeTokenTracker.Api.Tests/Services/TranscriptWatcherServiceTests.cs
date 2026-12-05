using ClaudeTokenTracker.Api.Services;

namespace ClaudeTokenTracker.Api.Tests.Services;

/// <summary>Covers <see cref="TranscriptWatcherService"/>.</summary>
public class TranscriptWatcherServiceTests
{
    private static readonly string Temp = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar);

    [Fact]
    public void NormalizePath_trims_spaces_quotes_and_the_trailing_separator()
    {
        var path = TranscriptWatcherService.NormalizePath($"  \"{Temp}{Path.DirectorySeparatorChar}\"  ");

        Assert.Equal(Temp, path);
    }

    [Fact]
    public void NormalizePath_expands_environment_variables_and_relative_parts()
    {
        Environment.SetEnvironmentVariable("CTT_TEST_ROOT", Temp);

        var path = TranscriptWatcherService.NormalizePath(Path.Combine("%CTT_TEST_ROOT%", "a", "..", "b"));

        Assert.Equal(Path.Combine(Temp, "b"), path);
    }
}
