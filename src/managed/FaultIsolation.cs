using System;

namespace BigWalkDLSS;

// Isolates an optional per-frame subsystem from the upscaler and from the other subsystems. The first
// failure is logged in full and repeats at most once per interval with a count. A run of consecutive
// failures disables the subsystem for the session instead of throwing every frame; limit 0 only rate-limits.
internal sealed class FaultGuard
{
    internal const int DefaultLimit = 5;
    private readonly string _name;
    private readonly Action<string> _log;
    private readonly int _limit;
    private readonly double _interval;
    private int _consecutive, _suppressed;
    private bool _reported;
    private double _nextReport;
    internal bool Disabled { get; private set; }

    internal FaultGuard(string name, Action<string> log, int limit = DefaultLimit, double interval = 10)
    { _name = name; _log = log; _limit = limit; _interval = interval; }

    internal void Run(Action action, double now, Action? disable = null)
    {
        if (Disabled) return;
        try { action(); _consecutive = 0; }
        catch (Exception error)
        {
            if (!Failed(error, now) || disable == null) return;
            try { disable(); }
            catch (Exception cleanup) { _log(_name + " cleanup after disabling failed: " + cleanup.GetType().Name + ": " + cleanup.Message); }
        }
    }

    internal void Succeeded() => _consecutive = 0;

    // Returns true when this failure disabled the subsystem.
    internal bool Failed(Exception error, double now)
    {
        _consecutive++;
        bool disable = _limit > 0 && _consecutive >= _limit;
        if (!_reported) { _reported = true; _nextReport = now + _interval; _log(_name + " failed; upscaling continues. " + error); }
        else if (disable || now >= _nextReport)
        {
            _log(_name + " failed again (" + (_suppressed + 1) + " since the last report): " + error.GetType().Name + ": " + error.Message);
            _suppressed = 0; _nextReport = now + _interval;
        }
        else _suppressed++;
        if (!disable) return false;
        Disabled = true;
        _log(_name + " is disabled until restart after " + _consecutive + " consecutive failures. Upscaling continues.");
        return true;
    }
}

// Back-off for a failing write: the first delay, doubled per failure up to the limit, reset by a success.
internal sealed class RetryBackoff
{
    private readonly double _first, _limit;
    private double _next = double.NegativeInfinity;
    internal double Delay { get; private set; }
    internal bool Failing => Delay > 0;

    internal RetryBackoff(double first, double limit) { _first = first; _limit = limit; }
    internal bool Ready(double now) => now >= _next;
    internal void Failed(double now) { Delay = Delay > 0 ? Math.Min(_limit, Delay * 2) : _first; _next = now + Delay; }
    internal void Succeeded() { Delay = 0; _next = double.NegativeInfinity; }
}
