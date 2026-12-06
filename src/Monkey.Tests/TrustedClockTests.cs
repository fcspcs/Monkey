using Monkey.Service;
using Xunit;

namespace Monkey.Tests;

public sealed class TrustedClockTests
{
    [Fact]
    public void Start_WallClockBehindPersisted_KeepsPersistedAndCountsTamper()
    {
        // Zwischen zwei Dienststarts wurde die Uhr zurueckgestellt: der alte
        // Stand gewinnt, sonst waere der Rueckwaertssprung ein Gratis-Tag.
        var future = DateTimeOffset.Now.AddHours(6);
        var clock = new TrustedClock(future, priorTamperEvents: 2);

        Assert.Equal(3, clock.TamperEvents);
        Assert.True(clock.Now >= future);
    }

    [Fact]
    public void Start_WallClockAhead_UsesWallClock()
    {
        var past = DateTimeOffset.Now.AddHours(-6);
        var clock = new TrustedClock(past, priorTamperEvents: 0);

        Assert.Equal(0, clock.TamperEvents);
        Assert.True((DateTimeOffset.Now - clock.Now).Duration() < TimeSpan.FromMinutes(1));
    }

    [Fact]
    public void Advance_ClockSetAhead_IsIgnored_AndCountedOnce()
    {
        var start = new DateTimeOffset(2026, 8, 16, 12, 0, 0, TimeSpan.FromHours(2));
        var wall = start;
        long tick = 1_000;
        var clock = new TrustedClock(null, 0, () => wall, () => tick, () => (ulong)tick * 10_000UL);

        void Step(TimeSpan wallJump = default)
        {
            tick += 5_000;
            wall += TimeSpan.FromSeconds(5) + wallJump;
            clock.Advance(TimeSpan.FromSeconds(10));
        }

        Step();
        Assert.Equal(0, clock.TamperEvents);
        Assert.Equal(start.AddSeconds(5), clock.Now);

        // Jemand stellt das Datum einen Tag vor. Die gefuehrte Uhr geht nicht
        // mit - und zaehlt den Sprung einmal, nicht bei jedem Tick danach.
        Step(TimeSpan.FromDays(1));
        Step();
        Step();
        Assert.Equal(1, clock.TamperEvents);
        Assert.Equal(start.AddSeconds(20), clock.Now);

        // Zurueckgestellt: beide Uhren passen wieder, die Systemuhr gilt.
        Step(TimeSpan.FromDays(-1));
        Assert.Equal(1, clock.TamperEvents);
        Assert.Equal(wall, clock.Now);

        // Ein zweiter Sprung ist ein zweites Ereignis.
        Step(TimeSpan.FromHours(3));
        Step();
        Assert.Equal(2, clock.TamperEvents);
    }

    [Fact]
    public void Start_ClockSetBack_IsNotCountedAgainByTheFirstTick()
    {
        var persisted = new DateTimeOffset(2026, 8, 16, 12, 0, 0, TimeSpan.FromHours(2));
        var wall = persisted.AddHours(-6);
        long tick = 1_000;
        var clock = new TrustedClock(persisted, 0, () => wall, () => tick, () => (ulong)tick * 10_000UL);
        Assert.Equal(1, clock.TamperEvents);

        tick += 5_000;
        wall += TimeSpan.FromSeconds(5);
        clock.Advance(TimeSpan.FromSeconds(10));

        Assert.Equal(1, clock.TamperEvents);
        Assert.Equal(persisted.AddSeconds(5), clock.Now);
    }

    [Fact]
    public void Advance_MovesForward_AndCapsAwakeTime()
    {
        var clock = new TrustedClock(null, 0);
        var before = clock.Now;

        Thread.Sleep(60);
        var (elapsed, awake) = clock.Advance(awakeCap: TimeSpan.FromMilliseconds(20));

        Assert.True(elapsed >= TimeSpan.FromMilliseconds(40), $"elapsed was {elapsed}");
        Assert.True(awake <= TimeSpan.FromMilliseconds(20), $"awake was {awake}");
        Assert.True(clock.Now >= before);
        Assert.Equal(0, clock.TamperEvents);
    }

    [Fact]
    public void Advance_AwakeNeverExceedsElapsedByMuch()
    {
        var clock = new TrustedClock(null, 0);

        Thread.Sleep(30);
        var (_, awake) = clock.Advance(awakeCap: TimeSpan.FromSeconds(10));

        // Wache Zeit kann nicht groesser sein als die Echtzeit seit Start (plus
        // Messrauschen der beiden Zaehler).
        Assert.True(awake < TimeSpan.FromSeconds(5), $"awake was {awake}");
    }
}
