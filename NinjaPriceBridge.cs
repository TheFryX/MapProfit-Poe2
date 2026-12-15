using ExileCore2;
using System.Diagnostics;
using ExileCore2.PoEMemory.Components;
using ExileCore2.PoEMemory.MemoryObjects;
using ExileCore2.PoEMemory.Models;
using MapProfit.Core;

namespace MapProfit;

internal sealed class NinjaPriceBridge(GameController controller)
{
    private Func<Entity, double>? _getValue;
    private Func<BaseItemType, double>? _getBaseValue;
    private BaseItemType? _chaosType;
    private long _nextConnect, _nextRate;
    private readonly Dictionary<string, (double? Price, long Expires)> _cache = [];
    private readonly Queue<string> _queue = new();
    private readonly Dictionary<string, Entity> _pending = [];
    public string Status { get; private set; } = "Waiting for NinjaPricer";
    public double? ChaosExalted { get; private set; }

    public double? GetUnitPrice(Entity entity, string key, long now)
    {
        if (_getValue == null) return null;
        if (_cache.TryGetValue(key, out var cached) && now < cached.Expires) return cached.Price;
        if (!_pending.ContainsKey(key)) _queue.Enqueue(key);
        _pending[key] = entity;
        return cached.Price;
    }

    public void Pump(long now)
    {
        if (now >= _nextConnect)
        {
            _nextConnect = now + 3000;
            try
            {
                var method = controller.PluginBridge.GetMethod<Func<Entity, double>>("NinjaPrice.GetValue");
                if (method != _getValue) { Clear(); _getValue = method; }
                // Chaos conversion is optional. Losing that method must not disable Exalted quotes.
                try { _getBaseValue = controller.PluginBridge.GetMethod<Func<BaseItemType, double>>("NinjaPrice.GetBaseItemTypeValue"); }
                catch { _getBaseValue = null; }
                if (_getBaseValue == null) { ChaosExalted = null; _nextRate = 0; }
                Status = _getValue == null ? "Enable NinjaPricer to get prices" : "NinjaPricer connected";
            }
            catch { Clear(); _getValue = null; _getBaseValue = null; ChaosExalted = null; Status = "NinjaPricer bridge unavailable"; }
        }
        if (_getBaseValue != null && now >= _nextRate)
        {
            try
            {
                _chaosType ??= controller.Files.BaseItemTypes.Translate("Metadata/Items/Currency/CurrencyRerollRare")
                    ?? controller.Files.BaseItemTypes.Contents.Values.FirstOrDefault(x => x.BaseName == "Chaos Orb");
                double rate = _chaosType != null ? _getBaseValue(_chaosType) : 0;
                ChaosExalted = double.IsFinite(rate) && rate > 0 ? rate : null;
                _nextRate = now + (ChaosExalted.HasValue ? 30000 : 3000);
            }
            catch { ChaosExalted = null; _nextRate = now + 3000; }
        }
        if (_getValue == null) return;
        long start = Stopwatch.GetTimestamp();
        int calls = 0;
        while (_queue.TryDequeue(out var key))
        {
            if (!_pending.Remove(key, out var entity)) continue;
            try
            {
                if (!entity.IsValid || entity.Address == 0) continue;
                int count = entity.GetComponent<Stack>()?.Size ?? 1;
                double? price = PriceMath.PerUnit(_getValue(entity), count);
                _cache[key] = (price, now + (price.HasValue ? 30000 : 1500));
            }
            catch
            {
                Status = "NinjaPricer not ready - retrying";
                _cache[key] = (null, now + 1500);
            }
            if (++calls >= 6 || Stopwatch.GetElapsedTime(start).TotalMilliseconds >= 3) break;
        }
    }
    public void Clear()
    {
        _cache.Clear(); _pending.Clear(); _queue.Clear();
        _chaosType = null; ChaosExalted = null; _nextRate = 0;
    }
}
