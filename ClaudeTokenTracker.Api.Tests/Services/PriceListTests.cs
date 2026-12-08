using ClaudeTokenTracker.Api.Models;
using ClaudeTokenTracker.Api.Services;

namespace ClaudeTokenTracker.Api.Tests.Services;

/// <summary>Covers <see cref="PriceList"/>.</summary>
public class PriceListTests
{
    private readonly PriceList prices = new(
    [
        new ModelPrice
        {
            Model = "claude-opus-5-5", InputPerMTok = 4m, OutputPerMTok = 20m,
            CacheWrite5mPerMTok = 5m, CacheWrite1hPerMTok = 8m, CacheReadPerMTok = 0.2m,
        },
        new ModelPrice
        {
            Model = "claude-opus-5-5", IsFast = true, InputPerMTok = 8m, OutputPerMTok = 40m,
            CacheWrite5mPerMTok = 10m, CacheWrite1hPerMTok = 16m, CacheReadPerMTok = 0.4m,
        },
    ]);

    [Fact]
    public void Prices_each_token_kind_at_its_own_rate()
    {
        var cost = prices.Cost(new UsageMessage
        {
            Model = "claude-opus-5-5", InputTokens = 1_000_000, OutputTokens = 1_000_000,
            CacheCreationTokens = 3_000_000, CacheWrite1hTokens = 2_000_000, CacheReadTokens = 10_000_000,
        });

        Assert.Equal(4m + 20m + 5m + 16m + 2m, cost);
    }

    [Fact]
    public void Adds_each_web_search_and_uses_the_fast_price_in_fast_mode()
    {
        var cost = prices.Cost(new UsageMessage
        {
            Model = "claude-opus-5-5", IsFast = true, OutputTokens = 1_000_000, WebSearchRequests = 3,
        });

        Assert.Equal(40.03m, cost);
    }

    [Fact]
    public void Matches_a_model_id_with_a_snapshot_date()
    {
        Assert.Equal(20m, prices.Cost(new UsageMessage { Model = "claude-opus-5-5-20260401", OutputTokens = 1_000_000 }));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("<synthetic>")]
    [InlineData("claude-opus-5-5-preview")]
    [InlineData("claude-opus-5")]
    public void Returns_null_for_a_model_without_a_price(string? model)
    {
        Assert.Null(prices.Cost(new UsageMessage { Model = model, OutputTokens = 1 }));
    }
}
