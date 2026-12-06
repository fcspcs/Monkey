using System.Diagnostics;
using System.IO.Pipes;
using Monkey.Core;
using Monkey.Service;
using Xunit;

namespace Monkey.Tests;

/// <summary>
/// Wer dem Dienst etwas ueber den Bildschirm erzaehlt, muss das installierte
/// Anzeigeprogramm sein - sonst liesse sich die Uhr mit einer einzigen
/// selbstgeschriebenen Anfrage anhalten. Siehe AGENTS.md.
/// </summary>
public sealed class PipeCallerTests
{
    private static readonly string ProgramDir = Path.Combine(Path.GetTempPath(), "MonkeyTests", "Program Files", "Monkey");
    private static readonly string Agent = Path.Combine(ProgramDir, "MonkeyAgent.exe");

    private static Request Heartbeat() => new()
    {
        Type = RequestType.Heartbeat,
        SessionId = 99,
        ScreensaverRunning = true,
        DisplayOff = true,
    };

    [Fact]
    public void IsAgentImage_OnlyTheAgentFromTheProgramFolder()
    {
        Assert.True(PipeCaller.IsAgentImage(Agent, ProgramDir));
        Assert.True(PipeCaller.IsAgentImage(Agent.ToUpperInvariant(), ProgramDir));
        Assert.True(PipeCaller.IsAgentImage(Agent, ProgramDir + Path.DirectorySeparatorChar));

        // Nach einem Update laeuft der alte Agent kurz von der Beiseite-Datei.
        Assert.True(PipeCaller.IsAgentImage(Agent + ".x3k2p1ab.q0z.old", ProgramDir));

        // Derselbe Name aus einem anderen Ordner ist irgendein Programm.
        Assert.False(PipeCaller.IsAgentImage(
            Path.Combine(Path.GetTempPath(), "MonkeyTests", "Downloads", "MonkeyAgent.exe"), ProgramDir));
        Assert.False(PipeCaller.IsAgentImage(
            Path.Combine(ProgramDir, "sub", "MonkeyAgent.exe"), ProgramDir));

        // Ein anderes Programm aus dem Programmordner auch.
        Assert.False(PipeCaller.IsAgentImage(Path.Combine(ProgramDir, "MonkeyService.exe"), ProgramDir));
        Assert.False(PipeCaller.IsAgentImage(Path.Combine(ProgramDir, "powershell.exe"), ProgramDir));

        Assert.False(PipeCaller.IsAgentImage(null, ProgramDir));
        Assert.False(PipeCaller.IsAgentImage(Agent, null));
        Assert.False(PipeCaller.IsAgentImage(string.Empty, string.Empty));
    }

    [Fact]
    public void Vouch_AnyOtherProgram_CannotReportAScreensaverOrADarkScreen()
    {
        var request = Heartbeat();
        var caller = new PipeCaller(7, Path.Combine(Path.GetTempPath(), "MonkeyTests", "Downloads", "script.exe"));

        PipeServer.Vouch(request, caller, ProgramDir, trustAnyCaller: false);

        Assert.False(request.ScreensaverRunning);
        Assert.False(request.DisplayOff);
    }

    [Fact]
    public void Vouch_TheSessionComesFromTheConnection_NotFromTheRequest()
    {
        var request = Heartbeat();

        PipeServer.Vouch(request, new PipeCaller(7, Agent), ProgramDir, trustAnyCaller: false);

        Assert.Equal(7, request.SessionId);
    }

    [Fact]
    public void Vouch_TheInstalledAgent_IsBelieved()
    {
        var request = Heartbeat();

        PipeServer.Vouch(request, new PipeCaller(7, Agent), ProgramDir, trustAnyCaller: false);

        Assert.True(request.ScreensaverRunning);
        Assert.True(request.DisplayOff);
    }

    [Fact]
    public void Vouch_UnknownCaller_IsNotBelieved()
    {
        // Liess sich der Aufrufer nicht feststellen, gilt er als nicht ausgewiesen.
        var unknown = Heartbeat();
        PipeServer.Vouch(unknown, default, ProgramDir, trustAnyCaller: false);
        Assert.False(unknown.ScreensaverRunning);
        Assert.False(unknown.DisplayOff);
        Assert.Equal(99, unknown.SessionId);

        // Der Agent-Pfad ohne festgestellte Sitzung genuegt ebenfalls nicht.
        var noSession = Heartbeat();
        PipeServer.Vouch(noSession, new PipeCaller(null, Agent), ProgramDir, trustAnyCaller: false);
        Assert.False(noSession.ScreensaverRunning);
        Assert.False(noSession.DisplayOff);
    }

    [Fact]
    public void Vouch_ConsoleTestRun_TrustsWhoeverCalls()
    {
        var request = Heartbeat();

        PipeServer.Vouch(request, default, ProgramDir, trustAnyCaller: true);

        Assert.True(request.ScreensaverRunning);
        Assert.True(request.DisplayOff);
    }

    [Fact]
    public async Task From_ARealPipe_NamesThisProcessAndItsSession()
    {
        // Die Abfrage selbst gibt es nur unter Windows - dort laeuft die CI.
        if (!OperatingSystem.IsWindows()) return;

        var name = "MonkeyTests." + Guid.NewGuid().ToString("N");
        await using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        await using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);

        var accepted = server.WaitForConnectionAsync();
        await client.ConnectAsync(5000);
        await accepted;

        var caller = PipeCaller.From(server);

        using var self = Process.GetCurrentProcess();
        Assert.Equal(self.SessionId, caller.SessionId);
        Assert.Equal(Environment.ProcessPath, caller.ImagePath, ignoreCase: true);

        // Und der Testlauf ist nicht der installierte Agent.
        Assert.False(caller.IsInstalledAgent(ProgramDir));
    }

    [Fact]
    public void DisplayWatch_Registers_AndWindowsReportsTheCurrentState()
    {
        if (!OperatingSystem.IsWindows()) return;

        Assert.True(DisplayWatch.Start());

        // Windows ruft gleich nach der Anmeldung mit dem aktuellen Stand zurueck.
        Assert.True(SpinWait.SpinUntil(() => DisplayWatch.ConsoleDisplayOff is not null, TimeSpan.FromSeconds(5)),
            "Windows did not report the console display state");
    }
}
