namespace MapProfit.Core;

public sealed record MapStatistics(int Count, double Profit, double Seconds)
{
    public double AverageProfit => Count > 0 ? Profit / Count : 0;
    public double AverageSeconds => Count > 0 ? Seconds / Count : 0;
    public bool HasRate => Count > 0 && Seconds >= 120;
    public double ExaltedPerHour => HasRate ? Profit * 3600 / Seconds : 0;

    public static MapStatistics From(ProfitSession session, int? limit = null)
    {
        var maps = session.Runs.Where(r => r.RateProfitExalted.HasValue && r.RateActiveSeconds > 0)
            .OrderByDescending(r => r.Started).AsEnumerable();
        if (limit.HasValue) maps = maps.Take(Math.Max(0, limit.Value));
        var selected = maps.ToArray();
        return new MapStatistics(selected.Length, selected.Sum(r => r.RateProfitExalted!.Value),
            selected.Sum(r => r.RateActiveSeconds));
    }
}

public sealed record SummaryLoot(string Name, int Quantity, double Exalted);

public sealed record MapExitSummary(string Name, double Profit, double Seconds, SummaryLoot[] TopLoot, long? GoldGained, double? GoldPerHour)
{
    public static MapExitSummary From(MapRun run, double minPrice = 0, Func<LootEntry, bool>? exclude = null) => new(run.Name, run.ProfitExalted, run.ActiveSeconds,
        run.Loot.Values.Where(e => e.Quantity > 0 && e.Exalted > 0 && e.UnpricedQuantity == 0 && (exclude == null || !exclude(e)))
            .GroupBy(e => e.Name)
            .Select(g => new SummaryLoot(g.Key, g.Sum(e => e.Quantity), g.Sum(e => e.Exalted)))
            .Where(e => minPrice <= 0 || e.Exalted >= minPrice - 1e-9)
            .OrderByDescending(e => e.Exalted).ThenBy(e => e.Name).Take(3).ToArray(),
        run.GoldStartSeconds.HasValue ? run.GoldGained : null, run.GoldPerHour);
}
