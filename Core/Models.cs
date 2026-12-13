using System.Text.Json.Serialization;

namespace MapProfit.Core;

public sealed record ItemSnapshot(string Key, string Name, int Quantity, double? UnitExalted, bool IsEquipped = false, bool IsNonUniqueEquipment = false, bool IsUnique = false);

public sealed class LootEntry
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public int Quantity { get; set; }
    public double? UnitExalted { get; set; }
    public double Exalted { get; set; }
    public int UnpricedQuantity { get; set; }
    public bool IsNonUniqueEquipment { get; set; }
    public bool IsUnique { get; set; }
    [JsonIgnore] public DateTimeOffset LastPickupUtc { get; set; }
}

public sealed class MapRun
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public DateTimeOffset Started { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastVisited { get; set; } = DateTimeOffset.UtcNow;
    public List<string> Areas { get; set; } = [];
    public double ActiveSeconds { get; set; }
    public double EntryCostExalted { get; set; }
    public double? RateProfitExalted { get; set; }
    public double RateActiveSeconds { get; set; }
    public Dictionary<string, LootEntry> Loot { get; set; } = [];
    [JsonIgnore] public double LootExalted => Loot.Values.Sum(x => x.Exalted);
    [JsonIgnore] public double ProfitExalted => LootExalted - EntryCostExalted;
    [JsonIgnore] public double ExaltedPerHour => ActiveSeconds >= 1 ? ProfitExalted * 3600 / ActiveSeconds : 0;
    public void CheckpointRate()
    {
        if (ActiveSeconds <= 0) return;
        RateProfitExalted = ProfitExalted;
        RateActiveSeconds = ActiveSeconds;
    }
}

public sealed class ProfitSession
{
    public int Version { get; set; } = 2;
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Character { get; set; } = "";
    public DateTimeOffset Started { get; set; } = DateTimeOffset.UtcNow;
    public Guid? CurrentRunId { get; set; }
    public List<MapRun> Runs { get; set; } = [];
    [JsonIgnore] public MapRun? Current => Runs.Find(x => x.Id == CurrentRunId);
    [JsonIgnore] public double ProfitExalted => Runs.Sum(x => x.ProfitExalted);
    [JsonIgnore] public double ActiveSeconds => Runs.Sum(x => x.ActiveSeconds);
    [JsonIgnore] public int RateMapCount => Runs.Count(x => x.RateProfitExalted.HasValue && x.RateActiveSeconds > 0);
    [JsonIgnore] public double RateSeconds => Runs.Where(x => x.RateProfitExalted.HasValue).Sum(x => x.RateActiveSeconds);
    [JsonIgnore] public bool HasReliableRate => RateMapCount > 0 && RateSeconds >= 120;
    [JsonIgnore] public double ExaltedPerHour => HasReliableRate
        ? Runs.Where(x => x.RateProfitExalted.HasValue).Sum(x => x.RateProfitExalted!.Value) * 3600 / RateSeconds : 0;
}

public static class PriceMath
{
    public static double? PerUnit(double total, int count) =>
        count > 0 && double.IsFinite(total) && total > 0 ? total / count : null;
}
