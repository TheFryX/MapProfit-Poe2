global using System;
global using System.Collections.Generic;
global using System.IO;
global using System.Linq;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using ExileCore2;
using ExileCore2.PoEMemory.Components;
using MapProfit.Core;

namespace MapProfit;

public sealed partial class MapProfitPlugin : BaseSettingsPlugin<MapProfitSettings>
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly GoldLedger _gold = new();
    private readonly InventoryLedger _ledger = new();
    private readonly SnapshotGate _gate = new();
    private RunTracker _tracker = new(new ProfitSession());
    private NinjaPriceBridge _prices = null!;
    private InventoryReader _inventory = null!;
    private long _nextPoll, _settleUntil, _lastTick, _nextSave;
    private string? _areaKey, _character, _sessionPath;
    private string _gameLifetime = "";
    private int _processId;
    private string _status = "Waiting for game";
    private string? _storageError;
    private string? _notice;
    private bool _wasPaused, _timing, _wasSuppressed;
    private Guid? _selectedRun;

    public override bool Initialise()
    {
        Name = "Map Profit";
        CanUseMultiThreading = false;
        _prices = new NinjaPriceBridge(GameController);
        _inventory = new InventoryReader(GameController, _prices);
        if (Settings.SettingsRevision < 2)
        {
            if (Settings.PollMs.Value == 150) Settings.PollMs.Value = 100;
            Settings.SettingsRevision = 2;
            SavePanelSettings();
        }
        return true;
    }

    public override void AreaChange(AreaInstance area)
    {
        _timing = false;
        _gold.Forget(); _ledger.Forget();
        _gate.Reset();
        _prices?.Clear();
        _settleUntil = _clock.ElapsedMilliseconds + Settings.SettleMs.Value;
        _nextPoll = 0;
    }

    public override void Tick()
    {
        long now = _clock.ElapsedMilliseconds;
        double elapsed = _lastTick == 0 ? 0 : (now - _lastTick) / 1000.0;
        _lastTick = now;
        if (!Settings.Enable || !GameController.InGame || GameController.IsLoading || GameController.Player == null)
        {
            _timing = false;
            _gold.Forget(); _ledger.Forget();
            _gate.Reset();
            _settleUntil = now + Settings.SettleMs.Value;
            _status = "Waiting for game / loading";
            return;
        }
        try
        {
            var area = GameController.Area.CurrentArea;
            if (area?.Area == null) { _gold.Forget(); _status = "Waiting for area"; return; }
            var process = GameController.Window.Process;
            if (_processId != process.Id)
            {
                _exitSummary = null;
                _processId = process.Id;
                _gameLifetime = process.Id + ":" + process.StartTime.ToUniversalTime().Ticks;
                _areaKey = null;
                _tracker = new RunTracker(_tracker.Session);
            }
            var playerName = GameController.Player.GetComponent<Player>()?.PlayerName;
            var league = GameController.IngameState.ServerData.League;
            if (string.IsNullOrWhiteSpace(playerName) || string.IsNullOrWhiteSpace(league)) { _gold.Forget(); _status = "Waiting for character and league"; return; }
            string character = league + " / " + playerName;
            if (_character != character && !LoadCharacter(character)) return;
            string key = _gameLifetime + ":" + area.Area.Id + ":" + area.Hash;
            bool peaceful = area.IsTown || area.IsHideout || area.IsPeaceful;
            if (_areaKey != key)
            {
                var previousRun = _tracker.Session.Current;
                bool wasInMap = _tracker.InCombatArea;
                _areaKey = key;
                _tracker.Enter(key, area.DisplayName, peaceful, Settings.GroupConnectedAreas.Value, 0);
                if (wasInMap && previousRun != null && (peaceful || _tracker.Session.Current?.Id != previousRun.Id))
                    QueueExitSummary(previousRun);
                AreaChange(area);
                SaveSession();
            }
            bool paused = Settings.Pause.Value;
            if (paused != _wasPaused)
            {
                _gold.Forget(); _ledger.Forget(); _gate.Reset(); _timing = false; _wasPaused = paused;
            }
            if (_timing && !paused && !peaceful && elapsed <= 2)
                _tracker.AddTime(elapsed);
            _timing = !paused && !peaceful;
            if (now >= _nextSave) { SaveSession(); _nextSave = now + 10000; }
            _prices.Pump(now);
            if (now < _nextPoll || now < _settleUntil) return;
            _nextPoll = now + Settings.PollMs.Value;
            var transfer = paused || peaceful ? null : ActiveTransferPanel();
            bool suppress = paused || peaceful || transfer != null;
            if (suppress != _wasSuppressed)
            {
                _gold.Forget(); _ledger.Forget(); _gate.Reset(); _wasSuppressed = suppress;
                if (!suppress)
                {
                    _settleUntil = Math.Max(_settleUntil, now + 300);
                    _status = "Waiting for inventory to settle";
                    return;
                }
            }
            if (suppress || _tracker.Session.Current == null)
            {
                _status = paused ? "Paused" : peaceful ? "In town - map suspended" :
                    transfer != null ? transfer + " open - not recording" : "Waiting for map";
                return;
            }
            // A missing price bridge or a failed inventory read must not stop gold tracking.
            try { _gold.Observe(_tracker.Session.Current, GameController.IngameState.ServerData.Gold); }
            catch { _gold.Forget(); }
            if (!_inventory.TryRead(now, _ledger.IsEquippedAddress, out var snapshot, out var equipped, out var reason))
            {
                _gate.Reset(); _status = reason; return;
            }
            if (!_ledger.HasBaseline && !_gate.Accept(snapshot))
            {
                _status = "Validating initial inventory"; return;
            }
            bool hadBaseline = _ledger.HasBaseline;
            _ledger.RememberEquipped(equipped);
            _ledger.Apply(snapshot, _tracker.Session.Current);
            _status = hadBaseline ? "Recording pickups and spending" : "Inventory baseline ready";
        }
        catch (Exception ex)
        {
            _gold.Forget(); _gate.Reset();
            _status = "Waiting for a valid read: " + ex.GetType().Name;
        }
    }

    private string? ActiveTransferPanel()
    {
        var ui = GameController.IngameState.IngameUi;
        // MarketPanel is a search container. ExileCore2 can report it visible
        // throughout combat. Only actual item transfer windows should pause pickups.
        if (ui.StashElement?.IsVisible == true) return "Stash";
        if (ui.GuildStashElement?.IsVisible == true) return "Guild stash";
        if (ui.TradeWindow?.IsVisible == true) return "Trade";
        if (ui.SellWindow?.IsVisible == true) return "Sell";
        if (ui.PurchaseWindow?.IsVisible == true) return "Purchase";
        if (ui.OfflineMerchantPanel?.IsVisible == true) return "Merchant";
        if (ui.CurrencyExchangePanel?.IsVisible == true) return "Currency exchange";
        if (ui.DisenchantWindow?.IsVisible == true) return "Disenchant";
        if (ui.VisibleGemcuttingWindow?.IsVisible == true) return "Gemcutting";
        return null;
    }

    private bool LoadCharacter(string character)
    {
        if (!SaveSession()) return false;
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(character)))[..16];
        string sessionPath = Path.Combine(ConfigDirectory, "Sessions", hash + ".json");
        var session = new ProfitSession { Character = character };
        _storageError = null;
        if (File.Exists(sessionPath))
        {
            try { session = SessionStore.Load(sessionPath); }
            catch (Exception ex)
            {
                string corrupt = sessionPath + ".unreadable-" + DateTime.UtcNow.Ticks;
                try { File.Copy(sessionPath, corrupt); }
                catch (Exception io) { _storageError = "Could not preserve unreadable history: " + io.Message; return false; }
                if (File.Exists(sessionPath + ".bak"))
                {
                    try { session = SessionStore.Load(sessionPath + ".bak"); _notice = "Recovered session from backup"; }
                    catch { _notice = "Invalid history preserved; started a new session"; }
                }
                else _notice = "Invalid history preserved; started a new session";
                LogError("Map Profit preserved unreadable history: " + ex.Message);
            }
        }
        _character = character;
        _exitSummary = null;
        _sessionPath = sessionPath;
        _tracker = new RunTracker(session);
        _areaKey = null;
        _selectedRun = null;
        _archivePreview = null;
        _archives.Clear();
        _showArchives = false;
        _gold.Forget(); _ledger.Forget(); _gate.Reset();
        return true;
    }

    private bool SaveSession()
    {
        if (_sessionPath == null) return true;
        try { SessionStore.Save(_sessionPath, _tracker.Session); _storageError = null; return true; }
        catch (Exception ex) { _storageError = "Save failed: " + ex.Message; return false; }
    }

    private void NewSession()
    {
        if (_sessionPath == null) return;
        try
        {
            _tracker.Session.Current?.CheckpointRate();
            string archive = Path.Combine(ConfigDirectory, "Sessions", "Archive", _tracker.Session.Id + ".json");
            SessionStore.Save(archive, _tracker.Session);
            var fresh = new ProfitSession { Character = _character! };
            SessionStore.Save(_sessionPath, fresh);
            _tracker = new RunTracker(fresh);
            _exitSummary = null;
            _areaKey = null;
            _selectedRun = null;
            _archivePreview = null;
            _gold.Forget(); _ledger.Forget(); _gate.Reset(); _timing = false;
            RefreshArchives();
            _notice = "New session started; previous session archived";
        }
        catch (Exception ex) { _storageError = "Session reset failed: " + ex.Message; }
    }

    private void NewRun()
    {
        if (_areaKey == null || !_tracker.InCombatArea) return;
        var area = GameController.Area.CurrentArea;
        _tracker.Enter(_areaKey, area.DisplayName, false, false, 0, true);
        _gold.Forget(); _ledger.Forget(); _gate.Reset();
        SaveSession();
    }

    private void Export(ProfitSession? session = null)
    {
        try
        {
            string path = Path.Combine(ConfigDirectory, "Exports", "MapProfit-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".csv");
            SessionStore.ExportCsv(path, session ?? _tracker.Session);
            _notice = "Exported: " + path;
        }
        catch (Exception ex) { _notice = "Export failed: " + ex.Message; }
    }

    public override void OnClose() => SaveSession();
    public override void OnUnload() => SaveSession();
    public override void OnPluginDestroyForHotReload() => SaveSession();
}
