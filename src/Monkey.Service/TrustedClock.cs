namespace Monkey.Service;

/// <summary>
/// Vom Dienst gefuehrte Uhr, die nicht an der Systemzeit haengt.
///
/// Der Fortschritt kommt aus Environment.TickCount64 (Zeit seit Systemstart,
/// Schlafphasen eingeschlossen). Die Systemzeit wird nur uebernommen, solange sie
/// dazu passt. Springt sie weiter, als der Tickzaehler es hergibt, wurde an der
/// Uhr gedreht: der Sprung wird verworfen und protokolliert.
///
/// Damit laesst sich ein Tagesbudget nicht dadurch erneuern, dass man das Datum
/// vorstellt.
/// </summary>
internal sealed class TrustedClock
{
    private const double ToleranceSeconds = 120;

    // Die drei Zeitquellen. Im Betrieb immer die des Systems; Tests haengen
    // eigene ein, weil sich ein Uhrensprung sonst nicht nachstellen laesst.
    private readonly Func<DateTimeOffset> _wall;
    private readonly Func<long> _tickMs;
    private readonly Func<ulong> _unbiased;

    private long _lastTick;
    private ulong _lastUnbiased;

    /// <summary>
    /// Die Systemuhr weicht gerade von der gefuehrten ab. Gezaehlt wird der
    /// Sprung, nicht jeder Tick danach: sonst stuende nach einer einzigen
    /// verstellten Uhr binnen einer Stunde eine dreistellige Zahl im Steuerpult.
    /// </summary>
    private bool _diverged;

    public DateTimeOffset Now { get; private set; }
    public int TamperEvents { get; private set; }

    public TrustedClock(
        DateTimeOffset? persisted,
        int priorTamperEvents,
        Func<DateTimeOffset>? wall = null,
        Func<long>? tickMs = null,
        Func<ulong>? unbiased = null)
    {
        _wall = wall ?? (() => DateTimeOffset.Now);
        _tickMs = tickMs ?? (() => Environment.TickCount64);
        _unbiased = unbiased ?? Native.GetUnbiasedInterruptTime;

        TamperEvents = priorTamperEvents;

        var now = _wall();
        if (persisted is { } previous && now < previous)
        {
            // Zwischen zwei Dienststarts ist die Uhr zurueckgestellt worden.
            // Der alte Stand gewinnt, sonst waere ein Rueckwaertssprung gratis.
            Now = previous;
            TamperEvents++;
            _diverged = true;
        }
        else
        {
            Now = now;
        }

        _lastTick = _tickMs();
        _lastUnbiased = _unbiased();
    }

    /// <summary>
    /// Uhr weiterstellen.
    /// </summary>
    /// <returns>
    /// Awake: tatsaechlich wache Zeit seit dem letzten Aufruf. Nur diese wird vom
    /// Guthaben abgezogen, damit ein Ruhezustand kein Kontingent verbrennt.
    /// </returns>
    public (TimeSpan Elapsed, TimeSpan Awake) Advance(TimeSpan awakeCap)
    {
        var tick = _tickMs();
        var elapsed = TimeSpan.FromMilliseconds(Math.Max(0, tick - _lastTick));
        _lastTick = tick;

        var unbiased = _unbiased();
        var awakeTicks = unbiased > _lastUnbiased ? (long)(unbiased - _lastUnbiased) : 0L;
        _lastUnbiased = unbiased;

        var awake = TimeSpan.FromTicks(awakeTicks);
        if (awake > awakeCap) awake = awakeCap;

        var expected = Now + elapsed;
        var wall = _wall();

        if (Math.Abs((wall - expected).TotalSeconds) > ToleranceSeconds)
        {
            // Die gefuehrte Uhr laeuft aus dem Tickzaehler weiter, bis die
            // Systemuhr wieder zu ihr passt.
            if (!_diverged) TamperEvents++;
            _diverged = true;
            Now = expected;
        }
        else
        {
            _diverged = false;
            Now = wall;
        }

        return (elapsed, awake);
    }
}
