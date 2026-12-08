using System.Text.RegularExpressions;
using ClaudeTokenTracker.Api.Data;
using ClaudeTokenTracker.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace ClaudeTokenTracker.Api.Services;

/// <summary>The price list that works out the list price of a usage row from the <see cref="ModelPrice"/> rows.</summary>
public partial class PriceList(IEnumerable<ModelPrice> prices)
{
    /// <summary>Price of one web search, in USD.</summary>
    private const decimal WebSearchUsd = 0.01m;

    private readonly Dictionary<(string Model, bool IsFast), ModelPrice> _prices =
        prices.ToDictionary(p => (p.Model, p.IsFast));

    /// <summary>Loads the price list from the database.</summary>
    public static async Task<PriceList> LoadAsync(UsageDbContext db, CancellationToken ct) =>
        new(await db.ModelPrices.AsNoTracking().ToListAsync(ct));

    /// <summary>Returns the list price of one usage row, in USD, or null for a model and speed without a price.</summary>
    public decimal? Cost(UsageMessage m)
    {
        if (m.Model is null || !_prices.TryGetValue((DatedSuffix().Replace(m.Model, ""), m.IsFast), out var p)) return null;
        var tokens = m.InputTokens * p.InputPerMTok + m.OutputTokens * p.OutputPerMTok
            + (m.CacheCreationTokens - m.CacheWrite1hTokens) * p.CacheWrite5mPerMTok
            + m.CacheWrite1hTokens * p.CacheWrite1hPerMTok + m.CacheReadTokens * p.CacheReadPerMTok;
        return tokens / 1_000_000m + m.WebSearchRequests * WebSearchUsd;
    }

    /// <summary>Returns the pattern of a snapshot date at the end of a model ID, as in <c>-20251001</c>.</summary>
    [GeneratedRegex(@"-\d{8}$")]
    private static partial Regex DatedSuffix();
}
