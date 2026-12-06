using System.Reflection;
using Monkey.Core;
using Monkey.Service;
using Xunit;

namespace Monkey.Tests;

public sealed class GuardEngineTests
{
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(1);

    // ------------------------------------------------------- Tagesgutschrift

    [Fact]
    public void FirstTick_GrantsFirstTopUp()
    {
        var engine = TestEnv.Engine(s => s.LastAccrualDate = null);

        engine.Tick(Tick);

        Assert.Equal(30 * 60, engine.Status().BalanceSeconds, 1);
    }

    [Fact]
    public void Tick_CreditsMissedDays_UpToCap()
    {
        var engine = TestEnv.Engine(s =>
        {
            s.LastAccrualDate = DateOnly.FromDateTime(DateTime.Now).AddDays(-5);
            s.Config.DailyGrantMinutes = 30;
            s.Config.CapMinutes = 60;
        });

        engine.Tick(Tick);

        // Fuenf verpasste Tage, aber der Deckel liegt bei 60 Minuten.
        Assert.Equal(3600, engine.Status().BalanceSeconds, 1);
    }

    // Ein neues Datum allein bringt keine Gutschrift - es muss auch ein Tag
    // vergangen sein. Sonst holte man sich die von morgen, indem man die
    // Zeitzone verstellt.

    [Fact]
    public void Tick_NewDateButNoDayPassed_WaitsWithTheAllowance()
    {
        // Der Kalender zeigt den naechsten Tag, aber der zuletzt gutgeschriebene
        // hat erst vor fuenf Stunden begonnen.
        var yesterday = DateOnly.FromDateTime(DateTime.Now).AddDays(-1);
        var engine = TestEnv.Engine(s =>
        {
            s.LastAccrualDate = yesterday;
            s.LastAccrualStart = DateTimeOffset.Now.AddHours(-5);
            s.BalanceSeconds = 100;
        });

        engine.Tick(Tick);
        engine.Tick(Tick);

        Assert.Equal(100, engine.Status().BalanceSeconds, 1);
        Assert.Equal(yesterday, TestEnv.PersistedOrFlushed(engine).LastAccrualDate);
    }

    [Fact]
    public void Tick_NewDateAndADayPassed_CreditsAndStartsAtMidnightAgain()
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var engine = TestEnv.Engine(s =>
        {
            s.LastAccrualDate = today.AddDays(-1);
            s.LastAccrualStart = DateTimeOffset.Now.AddHours(-23.5);
            s.BalanceSeconds = 100;
        });

        engine.Tick(Tick);

        Assert.Equal(100 + 30 * 60, engine.Status().BalanceSeconds, 1);

        var state = TestEnv.PersistedOrFlushed(engine);
        Assert.Equal(today, state.LastAccrualDate);
        Assert.Equal(DateTime.Today, state.LastAccrualStart!.Value.LocalDateTime);
    }

    [Fact]
    public void Tick_CalendarAheadOfTheClock_CreditsOnlyTheDaysThatPassed()
    {
        // Drei Kalendertage zurueck, aber erst gut zwei Tage vergangen: zwei
        // Gutschriften jetzt, die dritte, wenn ihre Zeit gekommen ist.
        var today = DateOnly.FromDateTime(DateTime.Now);
        var start = DateTimeOffset.Now.AddHours(-49);
        var engine = TestEnv.Engine(s =>
        {
            s.LastAccrualDate = today.AddDays(-3);
            s.LastAccrualStart = start;
            s.BalanceSeconds = 0;
        });

        engine.Tick(Tick);

        Assert.Equal(2 * 30 * 60, engine.Status().BalanceSeconds, 1);

        var state = TestEnv.PersistedOrFlushed(engine);
        Assert.Equal(today.AddDays(-1), state.LastAccrualDate);
        Assert.Equal(start.AddDays(2), state.LastAccrualStart);
    }

    [Fact]
    public void Tick_SameDay_GrantsNothingTwice()
    {
        var engine = TestEnv.Engine(s => s.BalanceSeconds = 100);

        engine.Tick(Tick);
        engine.Tick(Tick);

        Assert.Equal(100, engine.Status().BalanceSeconds, 1);
    }

    [Fact]
    public void Tick_BalanceAboveCap_IsNotTrimmed()
    {
        // Eine manuelle Gutschrift ueber dem Deckel bleibt stehen - sie waechst
        // nur nicht weiter.
        var engine = TestEnv.Engine(s =>
        {
            s.LastAccrualDate = DateOnly.FromDateTime(DateTime.Now).AddDays(-1);
            s.BalanceSeconds = 240 * 60 + 600;
        });

        engine.Tick(Tick);

        Assert.Equal(240 * 60 + 600, engine.Status().BalanceSeconds, 1);
    }

    // ------------------------------------------------------------ Verbrauch

    [Fact]
    public void Tick_ActiveSession_ConsumesBalance()
    {
        var engine = TestEnv.Engine(s => s.BalanceSeconds = 300, TestEnv.User());

        Thread.Sleep(150);
        engine.Tick(Tick);

        var balance = engine.Status(7).BalanceSeconds;
        Assert.InRange(balance, 290, 299.99);
        Assert.True(engine.Status(7).SessionElapsedSeconds > 0);
    }

    [Fact]
    public void Tick_LockedSession_DoesNotConsume()
    {
        var engine = TestEnv.Engine(s => s.BalanceSeconds = 300, TestEnv.User(locked: true));

        Thread.Sleep(100);
        engine.Tick(Tick);

        Assert.Equal(300, engine.Status().BalanceSeconds, 3);
    }

    [Fact]
    public void Tick_ScreensaverReported_DoesNotConsume()
    {
        var engine = TestEnv.Engine(s => s.BalanceSeconds = 300, TestEnv.User());
        engine.Handle(RequestType.Heartbeat, mutate: r => { r.SessionId = 7; r.ScreensaverRunning = true; });

        Thread.Sleep(100);
        engine.Tick(Tick);

        Assert.Equal(300, engine.Status().BalanceSeconds, 3);
    }

    [Fact]
    public void Tick_DisplayOffReported_DoesNotConsume()
    {
        var engine = TestEnv.Engine(s => s.BalanceSeconds = 300, TestEnv.User());
        engine.Handle(RequestType.Heartbeat, mutate: r => { r.SessionId = 7; r.DisplayOff = true; });

        Thread.Sleep(100);
        engine.Tick(Tick);

        Assert.Equal(300, engine.Status().BalanceSeconds, 3);
    }

    // Ob die Anzeige aus ist, weiss der Dienst von Windows selbst. Was das
    // Anzeigeprogramm dazu meldet, zaehlt dann nicht mehr.

    [Fact]
    public void Tick_DisplayOffSeenByTheService_PausesWithoutAnyAgent()
    {
        var engine = TestEnv.EngineSeeingDisplay(displayOff: true, consoleSession: 7,
            s => s.BalanceSeconds = 300, TestEnv.User());

        Thread.Sleep(100);
        engine.Tick(Tick);

        Assert.False(engine.Status(7).Counting);
        Assert.Equal(300, engine.Status().BalanceSeconds, 3);
    }

    [Fact]
    public void Tick_DisplayOn_AClaimThatItIsOffChangesNothing()
    {
        // Windows sagt: die Anzeige ist an. Dann haelt keine Meldung aus der
        // Sitzung die Uhr an - egal, wer sie schickt.
        var engine = TestEnv.EngineSeeingDisplay(displayOff: false, consoleSession: 7,
            s => s.BalanceSeconds = 300, TestEnv.User());
        engine.Handle(RequestType.Heartbeat, mutate: r => { r.SessionId = 7; r.DisplayOff = true; });

        Thread.Sleep(150);
        engine.Tick(Tick);

        Assert.True(engine.Status(7).Counting);
        Assert.InRange(engine.Status(7).BalanceSeconds, 290, 299.99);
    }

    [Fact]
    public void Tick_DisplayOffAtTheConsole_DoesNotPauseARemoteSession()
    {
        // Der Monitor am Rechner ist dunkel, aber gearbeitet wird per
        // Remotedesktop in Sitzung 7 - an der Konsole haengt Sitzung 1.
        var engine = TestEnv.EngineSeeingDisplay(displayOff: true, consoleSession: 1,
            s => s.BalanceSeconds = 300, TestEnv.User());
        engine.Handle(RequestType.Heartbeat, mutate: r => { r.SessionId = 7; r.DisplayOff = true; });

        Thread.Sleep(150);
        engine.Tick(Tick);

        Assert.True(engine.Status(7).Counting);
        Assert.InRange(engine.Status(7).BalanceSeconds, 290, 299.99);
    }

    [Fact]
    public void Tick_DisplayOn_ScreensaverFromTheAgent_StillPauses()
    {
        var engine = TestEnv.EngineSeeingDisplay(displayOff: false, consoleSession: 7,
            s => s.BalanceSeconds = 300, TestEnv.User());
        engine.Handle(RequestType.Heartbeat, mutate: r => { r.SessionId = 7; r.ScreensaverRunning = true; });

        Thread.Sleep(100);
        engine.Tick(Tick);

        Assert.Equal(300, engine.Status().BalanceSeconds, 3);
    }

    [Fact]
    public void Tick_DisplayOff_ButPauseSwitchedOff_Consumes()
    {
        var engine = TestEnv.EngineSeeingDisplay(displayOff: true, consoleSession: 7, s =>
        {
            s.BalanceSeconds = 300;
            s.Config.PauseOnScreensaver = false;
        }, TestEnv.User());

        Thread.Sleep(150);
        engine.Tick(Tick);

        Assert.InRange(engine.Status(7).BalanceSeconds, 290, 299.99);
    }

    [Fact]
    public void Tick_PauseCleared_ConsumesAgain()
    {
        // Eine Pause darf nicht kleben bleiben. Das ist die teuerste Sorte
        // Fehler, die dieses Werkzeug haben kann: Eine Uhr, die faelschlich
        // steht, zeigt nicht bloss falsch an - sie meldet auch nie mehr jemanden
        // ab, die Aufsicht ist damit still ausser Kraft. Genau so hat eine zu
        // grosszuegige Schonererkennung im Agent einmal einen ganzen Tag
        // verschluckt.
        var engine = TestEnv.Engine(s => s.BalanceSeconds = 300, TestEnv.User());

        engine.Handle(RequestType.Heartbeat, mutate: r =>
        {
            r.SessionId = 7;
            r.ScreensaverRunning = true;
            r.DisplayOff = true;
        });

        Thread.Sleep(100);
        engine.Tick(Tick);
        Assert.Equal(300, engine.Status().BalanceSeconds, 3);

        engine.Handle(RequestType.Heartbeat, mutate: r =>
        {
            r.SessionId = 7;
            r.ScreensaverRunning = false;
            r.DisplayOff = false;
        });

        Thread.Sleep(150);
        engine.Tick(Tick);

        var balance = engine.Status(7).BalanceSeconds;
        Assert.InRange(balance, 290, 299.99);
        Assert.True(engine.Status(7).SessionElapsedSeconds > 0);
    }

    [Fact]
    public void Tick_LogonScreenOnly_DoesNotConsume()
    {
        // Der Anmeldebildschirm ist eine aktive Sitzung ohne Benutzer - er darf
        // weder zaehlen noch als Anmeldung gelten.
        var logonScreen = new Native.SessionInfo(2, Native.WtsConnectState.Active, false, "");
        var engine = TestEnv.Engine(s => s.BalanceSeconds = 300, logonScreen);

        Thread.Sleep(100);
        engine.Tick(Tick);

        Assert.Equal(300, engine.Status().BalanceSeconds, 3);
        Assert.Null(engine.Status().SecondsUntilLogoff);
    }

    // ------------------------------------------------------------ Schonfrist

    [Fact]
    public void EmptyBalance_FreshLogin_GetsLoginGrace()
    {
        var engine = TestEnv.Engine(s => s.BalanceSeconds = 0, TestEnv.User());
        engine.Handle(RequestType.Heartbeat, mutate: r => r.SessionId = 7);

        engine.Tick(Tick);

        var status = engine.Status(7);
        Assert.NotNull(status.SecondsUntilLogoff);
        Assert.InRange(status.SecondsUntilLogoff!.Value, 110, 120);
        Assert.Equal(1, TestEnv.PersistedState().EmptyGraceRuns);
    }

    [Fact]
    public void EmptyBalance_GraceUsedUp_OnlySecondsRemain()
    {
        // Ab dem vierten Mal in Folge gibt es nur noch die Kurzfrist - das
        // Notfallfenster laesst sich nicht als Gratis-Kontingent melken.
        var engine = TestEnv.Engine(s =>
        {
            s.BalanceSeconds = 0;
            s.EmptyGraceRuns = 3;
        }, TestEnv.User());
        engine.Handle(RequestType.Heartbeat, mutate: r => r.SessionId = 7);

        engine.Tick(Tick);

        var status = engine.Status(7);
        Assert.NotNull(status.SecondsUntilLogoff);
        Assert.InRange(status.SecondsUntilLogoff!.Value, 0, 10);
    }

    [Fact]
    public void EmptyGraceRuns_ResetOnceBalanceReturns()
    {
        var engine = TestEnv.Engine(s =>
        {
            s.BalanceSeconds = 0;
            s.EmptyGraceRuns = 3;
        }, TestEnv.User());
        engine.Handle(RequestType.Heartbeat, mutate: r => r.SessionId = 7);
        engine.Tick(Tick);

        // Nachlegen beendet die Schonfrist, und mit Guthaben faellt der Zaehler
        // beim naechsten Tick auf null.
        engine.Handle(RequestType.AddTime, TestEnv.Password, r => r.Minutes = 30);
        engine.Tick(Tick);
        Assert.Null(engine.Status(7).SecondsUntilLogoff);

        // Wieder leer: Die naechste Schonfrist ist die erste einer neuen Serie -
        // volle Laenge statt Kurzfrist, und genau so steht es im Bestand.
        engine.Handle(RequestType.AddTime, TestEnv.Password, r => r.Minutes = -31);
        engine.Tick(Tick);

        var status = engine.Status(7);
        Assert.NotNull(status.SecondsUntilLogoff);
        Assert.InRange(status.SecondsUntilLogoff!.Value, 60, 90);
        Assert.Equal(1, TestEnv.PersistedState().EmptyGraceRuns);
    }

    // -------------------------------------------------------------- Warnung

    [Fact]
    public void Warning_FiresWhenBalanceCrossesThreshold()
    {
        var engine = TestEnv.Engine(s =>
        {
            s.BalanceSeconds = 5 * 60;
            s.Config.WarnMinutes = 10;
        }, TestEnv.User());
        engine.Handle(RequestType.Heartbeat, mutate: r => r.SessionId = 7);

        engine.Tick(Tick);

        Assert.Equal(10, engine.Status(7).WarningMinutes);
    }

    [Fact]
    public void Warning_NoSessions_DoesNotFire()
    {
        var engine = TestEnv.Engine(s =>
        {
            s.BalanceSeconds = 5 * 60;
            s.Config.WarnMinutes = 10;
        });

        engine.Tick(Tick);

        Assert.Null(engine.Status().WarningMinutes);
    }

    // ------------------------------------------------------------- Passwort

    [Fact]
    public void WrongPassword_FiveTimes_LocksOut()
    {
        var engine = TestEnv.Engine();

        Response last = Response.Success();
        for (var i = 0; i < 5; i++)
            last = engine.Handle(RequestType.AddTime, "falsch-falsch", r => r.Minutes = 30);

        Assert.False(last.Ok);
        Assert.Contains("Locked", last.Message);

        // Waehrend der Sperre hilft auch das richtige Passwort nicht.
        var during = engine.Handle(RequestType.AddTime, TestEnv.Password, r => r.Minutes = 30);
        Assert.False(during.Ok);
        Assert.Contains("Locked", during.Message);
    }

    [Fact]
    public void CorrectPassword_ResetsFailureCounter()
    {
        var engine = TestEnv.Engine();

        for (var i = 0; i < 4; i++)
            engine.Handle(RequestType.AddTime, "falsch-falsch", r => r.Minutes = 30);
        Assert.True(engine.Handle(RequestType.AddTime, TestEnv.Password, r => r.Minutes = 1).Ok);

        // Der Zaehler beginnt von vorn - vier weitere Fehlversuche sperren nicht.
        for (var i = 0; i < 4; i++)
            engine.Handle(RequestType.AddTime, "falsch-falsch", r => r.Minutes = 30);
        Assert.True(engine.Handle(RequestType.AddTime, TestEnv.Password, r => r.Minutes = 1).Ok);
    }

    [Fact]
    public void NoPasswordStored_NothingIsAuthorized()
    {
        // Wer die Zustandsdatei loescht, bekommt dadurch kein offenes Tor.
        var engine = TestEnv.Engine(s =>
        {
            s.PasswordHash = null;
            s.PasswordSalt = null;
            s.PasswordIterations = 0;
        });

        var response = engine.Handle(RequestType.AddTime, "irgendwas", r => r.Minutes = 30);

        Assert.False(response.Ok);
        Assert.Contains("No master password", response.Message);
    }

    // ------------------------------------------------------------ Nachlegen

    [Fact]
    public void AddTime_OverPerGoLimit_IsRejected()
    {
        var engine = TestEnv.Engine(s => s.Config.MaxManualGrantMinutes = 240);

        var response = engine.Handle(RequestType.AddTime, TestEnv.Password, r => r.Minutes = 241);

        Assert.False(response.Ok);
        Assert.Contains("per go", response.Message);
    }

    [Fact]
    public void AddTime_ResetsEvolutionToStageOne()
    {
        var engine = TestEnv.Engine(s =>
        {
            s.BalanceSeconds = 4 * 1800;
            s.EarnedSeconds = 4 * 1800; // Stufe 4 bei 30 min Tagesbudget
        });
        Assert.Equal(4, engine.Status().EvolutionStage);

        engine.Handle(RequestType.AddTime, TestEnv.Password, r => r.Minutes = 10);

        // Dazugekauft ist nicht gespart.
        Assert.Equal(1, engine.Status().EvolutionStage);
    }

    [Fact]
    public void AddTime_NegativeMinutes_FloorsAtZero()
    {
        var engine = TestEnv.Engine(s => s.BalanceSeconds = 300);

        var response = engine.Handle(RequestType.AddTime, TestEnv.Password, r => r.Minutes = -30);

        Assert.True(response.Ok);
        Assert.Equal(0, engine.Status().BalanceSeconds, 1);
    }

    [Fact]
    public void AddTime_ZeroMinutes_IsRejectedWithoutPasswordCheck()
    {
        var engine = TestEnv.Engine();

        var response = engine.Handle(RequestType.AddTime, TestEnv.Password, r => r.Minutes = 0);

        Assert.False(response.Ok);
    }

    // ---------------------------------------------------------------- Pause

    [Fact]
    public void Pause_IsGone_TheRequestIsUnknown()
    {
        // Die Pause wurde entfernt - ein Agent alter Fassung, der sie noch
        // anfragt, bekommt eine Absage statt einer stillen Wirkung.
        var engine = TestEnv.Engine();

        var response = engine.Handle("pause", TestEnv.Password, r => r.Minutes = 60);

        Assert.False(response.Ok);
        Assert.Contains("Unknown request", response.Message);
    }

    // ------------------------------------------------- Ohne Passwort geht nichts

    // Die Grundregel des ganzen Werkzeugs - siehe AGENTS.md: Wer vor dem PC
    // sitzt, kann sich allein weder Zeit geben noch die Uhr anhalten. Dafuer
    // braucht es das Master-Passwort oder den gekoppelten Freund, also einen
    // zweiten Menschen. Diese Liste ist deshalb absichtlich kurz und enthaelt
    // nur Anfragen, die Auskunft geben oder den Sitzungszustand melden.
    //
    // Schlaegt einer der Tests hier fehl, weil eine neue Anfrage ohne Passwort
    // dazugekommen ist: nicht die Liste erweitern, sondern AGENTS.md lesen.
    private static readonly string[] AnsweredWithoutPassword =
    [
        RequestType.Status,
        RequestType.Heartbeat,
        RequestType.History,
    ];

    private static List<string> AllRequestTypes() =>
        typeof(RequestType)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();

    [Fact]
    public void EveryRequestBeyondReporting_IsRefusedWithoutTheMasterPassword()
    {
        var guarded = AllRequestTypes().Except(AnsweredWithoutPassword).ToList();
        Assert.Contains(RequestType.AddTime, guarded);

        foreach (var type in guarded)
        {
            var engine = TestEnv.Engine(s => s.BalanceSeconds = 300);

            // Alles mitgeben, was eine Anfrage brauchen koennte - nur kein Passwort.
            var response = engine.Handle(type, password: null, r =>
            {
                r.SessionId = 7;
                r.Minutes = 30;
                r.NewPassword = "a-new-password-long-enough";
                r.Config = new GuardConfig { DailyGrantMinutes = 600, CapMinutes = 6000 };
            });

            Assert.False(response.Ok, $"'{type}' was answered without the master password.");
            Assert.Equal(300, engine.Status().BalanceSeconds, 1);
            Assert.Equal(30, engine.Status().DailyGrantMinutes);
        }
    }

    [Fact]
    public void RequestsWithoutPassword_NeitherAddTime_NorStopTheClock()
    {
        foreach (var type in AnsweredWithoutPassword)
        {
            var engine = TestEnv.Engine(s => s.BalanceSeconds = 300, TestEnv.User());

            // Dieselben Felder wie oben: nichts davon darf ohne Passwort wirken.
            var response = engine.Handle(type, password: null, r =>
            {
                r.SessionId = 7;
                r.Minutes = 30;
                r.Config = new GuardConfig { DailyGrantMinutes = 600, CapMinutes = 6000 };
            });
            Assert.True(response.Ok);

            Thread.Sleep(150);
            engine.Tick(Tick);

            // Die Uhr laeuft weiter, und mehr als vorher ist es nicht geworden.
            var status = engine.Status(7);
            Assert.True(status.Counting, $"'{type}' stopped the clock without the master password.");
            Assert.InRange(status.BalanceSeconds, 290, 299.99);
            Assert.Equal(30, status.DailyGrantMinutes);
        }
    }

    [Fact]
    public void FreeDay_IsGone_TheRequestIsUnknown()
    {
        // Die freien Tage ohne Passwort (1.5.0 bis 1.8.0) wurden entfernt. Ein
        // Agent alter Fassung, der sie noch anfragt, bekommt eine Absage - und
        // die Uhr laeuft weiter.
        var engine = TestEnv.Engine(s => s.BalanceSeconds = 300, TestEnv.User());

        var response = engine.Handle("freeday", mutate: r => r.SessionId = 7);

        Assert.False(response.Ok);
        Assert.Contains("Unknown request", response.Message);

        Thread.Sleep(150);
        engine.Tick(Tick);
        Assert.InRange(engine.Status(7).BalanceSeconds, 290, 299.99);
    }

    [Fact]
    public void StateWithAFreeDayTakenToday_CountsAgainAfterTheUpdate()
    {
        // So sieht die Zustandsdatei aus, die 1.8.0 hinterlaesst, wenn heute
        // ein freier Tag genommen wurde. Die Felder kennt niemand mehr - sie
        // duerfen weder das Laden verhindern noch die Uhr weiter anhalten.
        var today = DateOnly.FromDateTime(DateTime.Now).ToString("yyyy-MM-dd");
        var json = TestEnv.NewState(s => s.BalanceSeconds = 300).ToJson();
        json = json.Insert(json.IndexOf('{') + 1,
            $"\n  \"FreeDayDates\": [\"{today}\"],\n  \"FreeDayDate\": \"{today}\",");
        json = json.Replace("\"Config\": {", "\"Config\": {\n    \"WeeklyFreeDay\": true,");
        Assert.Contains("WeeklyFreeDay", json);

        TestEnv.FreshDataDir();
        File.WriteAllText(Paths.StateFile, json);
        var engine = TestEnv.NewEngine(TestEnv.User());

        Thread.Sleep(150);
        engine.Tick(Tick);

        var status = engine.Status(7);
        Assert.True(status.PasswordConfigured);
        Assert.True(status.Counting);
        Assert.InRange(status.BalanceSeconds, 290, 299.99);
    }

    // -------------------------------------------------------- Einstellungen

    [Fact]
    public void SetConfig_ClampsValues_AndKeepsMaxManualGrant()
    {
        var engine = TestEnv.Engine(s => s.Config.MaxManualGrantMinutes = 120);

        var response = engine.Handle(RequestType.SetConfig, TestEnv.Password, r => r.Config = new GuardConfig
        {
            DailyGrantMinutes = 100_000,   // -> 1440
            CapMinutes = 1,                // -> mindestens Tagesbudget
            WarnMinutes = 0,               // -> 1
            GraceSeconds = 1,              // -> 10
            LoginGraceSeconds = 100_000,   // -> 3600
            MaxManualGrantMinutes = 100_000,
        });

        Assert.True(response.Ok);
        var config = engine.Status().Config!;
        Assert.Equal(1440, config.DailyGrantMinutes);
        Assert.Equal(1440, config.CapMinutes);
        Assert.Equal(1, config.WarnMinutes);
        Assert.Equal(10, config.GraceSeconds);
        Assert.Equal(3600, config.LoginGraceSeconds);

        // Das Pro-Vorgang-Limit wird bei der Installation festgelegt und laesst
        // sich hier nicht aufweichen.
        Assert.Equal(120, config.MaxManualGrantMinutes);
    }

    [Fact]
    public void ChangePassword_EnforcesMinimumLength()
    {
        var engine = TestEnv.Engine();

        var tooShort = engine.Handle(RequestType.ChangePassword, TestEnv.Password,
            r => r.NewPassword = new string('x', PasswordHash.MinimumLength - 1));

        Assert.False(tooShort.Ok);
        Assert.Contains($"{PasswordHash.MinimumLength}", tooShort.Message);
    }

    [Fact]
    public void ChangePassword_OldStopsWorking_NewWorks()
    {
        var engine = TestEnv.Engine();
        const string newPassword = "ein-ganz-neues-passwort";

        Assert.True(engine.Handle(RequestType.ChangePassword, TestEnv.Password,
            r => r.NewPassword = newPassword).Ok);

        Assert.False(engine.Handle(RequestType.AddTime, TestEnv.Password, r => r.Minutes = 1).Ok);
        Assert.True(engine.Handle(RequestType.AddTime, newPassword, r => r.Minutes = 1).Ok);
    }

    // ----------------------------------------------------------- Fernzugriff

    [Fact]
    public void RemoteAdd_CreditsBalance_AndResetsEvolution()
    {
        var engine = TestEnv.Engine(s =>
        {
            s.BalanceSeconds = 3600;
            s.EarnedSeconds = 3600;
        });

        var results = engine.ApplyRemoteCommands([new RemoteCommand("c1", "add", 30)]);

        Assert.True(Assert.Single(results).Ok);
        Assert.Equal(3600 + 1800, engine.Status().BalanceSeconds, 1);
        Assert.Equal(1, engine.Status().EvolutionStage);
    }

    [Fact]
    public void RemoteAdd_KnowsNoPerGoLimit()
    {
        // Der Deckel des Passwort-Nachlegens gilt fuer den Freund nicht:
        // er ist eine gekoppelte Vertrauensrolle und gibt, was er will.
        var engine = TestEnv.Engine(s => s.Config.MaxManualGrantMinutes = 30);

        var results = engine.ApplyRemoteCommands([new RemoteCommand("c1", "add", 100_000)]);

        Assert.True(Assert.Single(results).Ok);
        Assert.Equal(100_000 * 60.0, engine.Status().BalanceSeconds, 1);
    }

    [Fact]
    public void RemoteCommand_SameIdTwice_RunsOnlyOnce()
    {
        var engine = TestEnv.Engine();

        var first = engine.ApplyRemoteCommands([new RemoteCommand("c1", "add", 30)]);
        var second = engine.ApplyRemoteCommands([new RemoteCommand("c1", "add", 30)]);

        Assert.True(Assert.Single(first).Ok);
        Assert.True(Assert.Single(second).Ok);
        Assert.Equal("Already done.", second[0].Message);
        Assert.Equal(1800, engine.Status().BalanceSeconds, 1);
    }

    [Fact]
    public void RemoteBanana_UnlocksTheRestOfTheDay()
    {
        var engine = TestEnv.Engine(s =>
        {
            s.BalanceSeconds = 60;
            s.EarnedSeconds = 60;
        });

        var results = engine.ApplyRemoteCommands([new RemoteCommand("b1", "banana", 0)]);

        Assert.True(Assert.Single(results).Ok);
        Assert.Contains("Banana", results[0].Message);

        // Bis Mitternacht der lokalen Uhr, mit etwas Toleranz fuer die Laufzeit
        // des Tests selbst.
        var untilMidnight = (DateTime.Today.AddDays(1) - DateTime.Now).TotalSeconds;
        Assert.InRange(engine.Status().BalanceSeconds, untilMidnight - 5, untilMidnight + 5);

        // Geschenkt ist nicht gespart - der Affe faengt von vorn an.
        Assert.Equal(1, engine.Status().EvolutionStage);
    }

    [Fact]
    public void RemoteBanana_NeverReduces()
    {
        // Wer schon mehr hat als der Resttag lang ist, behaelt es.
        var engine = TestEnv.Engine(s => s.BalanceSeconds = 200_000);

        var results = engine.ApplyRemoteCommands([new RemoteCommand("b1", "banana", 0)]);

        Assert.True(Assert.Single(results).Ok);
        Assert.Contains("already free", results[0].Message);
        Assert.Equal(200_000, engine.Status().BalanceSeconds, 1);
    }

    [Fact]
    public void RemoteBanana_RemembersWhatItGave()
    {
        var engine = TestEnv.Engine(s => s.BalanceSeconds = 600);

        var results = engine.ApplyRemoteCommands([new RemoteCommand("b1", "banana", 0)]);
        Assert.Contains("expires", Assert.Single(results).Message);

        var untilMidnight = (DateTime.Today.AddDays(1) - DateTime.Now).TotalSeconds;
        var state = TestEnv.PersistedState();
        Assert.Equal(DateOnly.FromDateTime(DateTime.Now), state.BananaDate);
        Assert.InRange(state.BananaSeconds, untilMidnight - 600 - 5, untilMidnight - 600 + 5);

        var snapshot = engine.BuildTelegramSnapshot();
        Assert.Equal(DateTime.Now.ToString("yyyy-MM-dd"), snapshot.BananaDate);
        Assert.Equal(state.BananaSeconds, snapshot.BananaSeconds, 1);
    }

    [Fact]
    public void Banana_UnusedRest_ExpiresWithTheDay()
    {
        // Gestern kam die Banane, neun Stunden lagen auf dem Konto, davon acht
        // geschenkt und nicht verbraucht. Heute bleibt die eine Stunde, die
        // vorher schon da war - plus die neue Tagesgutschrift.
        var yesterday = DateOnly.FromDateTime(DateTime.Now).AddDays(-1);
        var engine = TestEnv.Engine(s =>
        {
            s.LastAccrualDate = yesterday;
            s.BalanceSeconds = 9 * 3600;
            s.BananaDate = yesterday;
            s.BananaSeconds = 8 * 3600;
        });

        engine.Tick(Tick);

        Assert.Equal(3600 + 30 * 60, engine.Status().BalanceSeconds, 1);

        var state = TestEnv.PersistedState();
        Assert.Null(state.BananaDate);
        Assert.Equal(0, state.BananaSeconds);

        // Der Abzug steht in der Rueckschau beim Tag der Banane.
        var day = Assert.Single(state.History, d => d.Date == yesterday);
        Assert.Equal(8 * 3600, day.RemovedSeconds, 1);
        Assert.Equal(3600, day.BalanceEndSeconds, 1);
    }

    [Fact]
    public void Banana_OnItsOwnDay_IsNotTakenBack()
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var engine = TestEnv.Engine(s =>
        {
            s.BalanceSeconds = 9 * 3600;
            s.BananaDate = today;
            s.BananaSeconds = 8 * 3600;
        });

        engine.Tick(Tick);

        Assert.Equal(9 * 3600, engine.Status().BalanceSeconds, 1);
    }

    [Fact]
    public void Banana_IsSpentBeforeTheOwnBalance()
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var engine = TestEnv.Engine(s =>
        {
            s.BalanceSeconds = 300;
            s.BananaDate = today;
            s.BananaSeconds = 100;
        }, TestEnv.User());

        Thread.Sleep(150);
        engine.Tick(Tick);
        engine.Flush();

        var state = TestEnv.PersistedState();
        var used = 300 - state.BalanceSeconds;
        Assert.InRange(used, 0.01, 10);
        Assert.Equal(100 - used, state.BananaSeconds, 3);
    }

    [Fact]
    public void Banana_ExpiryNeverTakesMoreThanIsThere()
    {
        // Mehr als das Guthaben kann nicht verfallen - und nimmt jemand per
        // Passwort Zeit weg, schrumpft der offene Rest der Banane mit.
        var yesterday = DateOnly.FromDateTime(DateTime.Now).AddDays(-1);
        var engine = TestEnv.Engine(s =>
        {
            s.LastAccrualDate = DateOnly.FromDateTime(DateTime.Now);
            s.BalanceSeconds = 600;
            s.BananaDate = yesterday;
            s.BananaSeconds = 5000;
        });

        engine.Tick(Tick);
        Assert.Equal(0, engine.Status().BalanceSeconds, 1);

        var second = TestEnv.Engine(s =>
        {
            s.BalanceSeconds = 3600;
            s.BananaDate = DateOnly.FromDateTime(DateTime.Now);
            s.BananaSeconds = 3000;
        });
        second.Handle(RequestType.AddTime, TestEnv.Password, r => r.Minutes = -50);

        Assert.Equal(600, TestEnv.PersistedState().BananaSeconds, 1);
    }

    [Fact]
    public void RemotePauseAndResume_AreRefusedWithAnExplanation()
    {
        // Ein noch nicht aktualisierter Worker kann sie weiterhin zustellen.
        var engine = TestEnv.Engine(s => s.BalanceSeconds = 300, TestEnv.User());

        var results = engine.ApplyRemoteCommands(
        [
            new RemoteCommand("p1", "pause", 60),
            new RemoteCommand("r1", "resume", 0),
        ]);

        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.False(r.Ok));
        Assert.All(results, r => Assert.Contains("removed", r.Message));

        // Und die Uhr laeuft unbeirrt weiter.
        Thread.Sleep(100);
        engine.Tick(Tick);
        Assert.True(engine.Status().BalanceSeconds < 300);
    }

    [Fact]
    public void RemoteCommand_UnknownOrInvalid_IsRejected()
    {
        var engine = TestEnv.Engine();

        var results = engine.ApplyRemoteCommands(
        [
            new RemoteCommand("u1", "unlock", 0),
            new RemoteCommand("u2", "add", 0),
            new RemoteCommand("u3", "add", -5),
            new RemoteCommand("", "add", 30),
            new RemoteCommand(new string('x', 65), "add", 30),
        ]);

        // Leere und ueberlange IDs werden still uebersprungen, der Rest quittiert.
        Assert.Equal(3, results.Count);
        Assert.All(results, r => Assert.False(r.Ok));
        Assert.Equal(0, engine.Status().BalanceSeconds, 1);
    }

    [Fact]
    public void RemoteCommandIds_EvictOldest_AfterSixtyFour()
    {
        var engine = TestEnv.Engine(s => s.Config.MaxManualGrantMinutes = 240);

        engine.ApplyRemoteCommands([new RemoteCommand("first", "add", 1)]);
        for (var i = 0; i < 64; i++)
            engine.ApplyRemoteCommands([new RemoteCommand($"filler-{i}", "add", 1)]);

        // "first" ist aus dem Gedaechtnis gefallen - der Schutz ist ein Ring,
        // kein ewiges Register. Der Worker loescht quittierte Befehle ohnehin.
        var again = engine.ApplyRemoteCommands([new RemoteCommand("first", "add", 1)]);
        Assert.NotEqual("Already done.", again[0].Message);
    }

    // ------------------------------------------------------------- Snapshot

    [Fact]
    public void Snapshot_CarriesEverythingTheWorkerNeeds()
    {
        var engine = TestEnv.Engine(s =>
        {
            s.BalanceSeconds = 1234;
            s.EarnedSeconds = 600;
            s.LastAccrualDate = new DateOnly(2026, 8, 10);
            s.Config.DailyGrantMinutes = 30;
            s.Config.CapMinutes = 240;
            s.Config.MaxManualGrantMinutes = 120;
        });

        var snapshot = engine.BuildTelegramSnapshot();

        Assert.Equal(1234, snapshot.BalanceSeconds, 1);
        Assert.Equal(600, snapshot.EarnedSeconds, 1);
        Assert.Equal(30, snapshot.DailyGrantMinutes);
        Assert.Equal(240, snapshot.CapMinutes);
        Assert.Equal("2026-08-10", snapshot.LastAccrualDate);
        Assert.Equal((int)DateTimeOffset.Now.Offset.TotalMinutes, snapshot.TzOffsetMinutes);
        Assert.False(snapshot.Counting);
        Assert.True(Math.Abs(snapshot.SavedAtUtcMs - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) < 5_000);
    }

    [Fact]
    public void TelegramApiToken_SurvivesReconfiguration_AndDiesWithTheLink()
    {
        var engine = TestEnv.Engine();

        engine.SetTelegram(true, "https://monkey-telegram-x.example.workers.dev", "chiffrat",
            managed: true, cloudflareAccountId: new string('a', 32),
            scriptName: "monkey-telegram-x", kvNamespaceId: "kv1", workerVersion: 2);
        engine.StoreTelegramApiToken("token-chiffrat");

        Assert.Equal("token-chiffrat", engine.TelegramConfig().ApiTokenProtected);
        Assert.Equal("token-chiffrat", TestEnv.PersistedState().Telegram.ApiTokenProtected);

        // Ein spaeteres SetTelegram (etwa nach einem Worker-Update) darf das
        // Token nicht wegraeumen - sonst waere jedes Update das letzte
        // automatische.
        engine.SetTelegram(true, "https://monkey-telegram-x.example.workers.dev", "chiffrat",
            managed: true, cloudflareAccountId: new string('a', 32),
            scriptName: "monkey-telegram-x", kvNamespaceId: "kv1", workerVersion: 3);
        Assert.Equal("token-chiffrat", engine.TelegramConfig().ApiTokenProtected);

        // Mit der Anbindung faellt auch der Schluessel zu ihr.
        engine.SetTelegram(false, null, null);
        Assert.Null(engine.TelegramConfig().ApiTokenProtected);
        Assert.Null(TestEnv.PersistedState().Telegram.ApiTokenProtected);
    }

    [Fact]
    public void Status_ReflectsTelegramLink()
    {
        var engine = TestEnv.Engine();
        var accountId = new string('a', 32);

        engine.SetTelegram(true, "https://monkey-telegram-x.example.workers.dev", "chiffrat",
            managed: true, cloudflareAccountId: accountId,
            scriptName: "monkey-telegram-x", kvNamespaceId: "kv1", workerVersion: 2);
        engine.ReportTelegramSync(false, "boom");

        var status = engine.Status();
        Assert.True(status.TelegramEnabled);
        Assert.Equal("monkey-telegram-x.example.workers.dev", status.TelegramWorkerHost);
        Assert.True(status.TelegramWorkerManaged);
        Assert.Equal(2, status.TelegramWorkerVersion);
        Assert.Equal(accountId, status.TelegramCloudflareAccountId);
        Assert.Equal("boom", status.TelegramLastError);
        Assert.Null(status.TelegramLastSyncSecondsAgo);

        engine.ReportTelegramSync(true, null);
        status = engine.Status();
        Assert.Null(status.TelegramLastError);
        Assert.NotNull(status.TelegramLastSyncSecondsAgo);

        // Trennen raeumt alle Metadaten weg.
        engine.SetTelegram(false, null, null);
        status = engine.Status();
        Assert.False(status.TelegramEnabled);
        Assert.Null(status.TelegramWorkerHost);
        Assert.False(status.TelegramWorkerManaged);
        Assert.Null(status.TelegramWorkerVersion);
    }

    [Fact]
    public void UnknownRequestType_Fails()
    {
        var engine = TestEnv.Engine();

        Assert.False(engine.Handle("gibtsnicht").Ok);
    }
}
