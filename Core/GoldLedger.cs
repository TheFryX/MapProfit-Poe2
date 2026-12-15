namespace MapProfit.Core;

// Keep the wallet baseline in memory only. Reconnecting and changing characters
// must never turn an existing balance into a pickup.
internal sealed class GoldLedger
{
    private MapRun? _run;
    private long _balance;
    private bool _pendingZero;

    public void Forget()
    {
        _run = null;
        _pendingZero = false;
    }

    public void Observe(MapRun run, long balance)
    {
        if (balance < 0) { Forget(); return; }
        if (_run != run)
        {
            _run = run;
            _balance = balance;
            _pendingZero = false;
            run.GoldStartSeconds ??= run.ActiveSeconds;
            return;
        }

        // A transient zero during a UI refresh must not credit the full wallet.
        if (balance == 0 && _balance > 0 && !_pendingZero)
        {
            _pendingZero = true;
            return;
        }
        _pendingZero = false;
        if (balance > _balance) run.GoldGained += balance - _balance;
        _balance = balance;
    }
}
