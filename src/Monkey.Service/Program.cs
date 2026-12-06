using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using Monkey.Core;
using Monkey.Service;

if (args.Length > 0 && !args[0].StartsWith('-'))
    return Cli.Run(args);

var runningAsService = WindowsServiceHelpers.IsWindowsService();

if (runningAsService)
{
    // Bei jedem Start alle Riegel wieder aufrichten. Wer einen entfernt hat,
    // findet ihn nach dem naechsten Start - oder dem naechsten Watchdog-Tick -
    // wieder vor.
    SelfProtect.ApplyAll();
}
#if DEBUG
else
{
    // Umleitung und Trockenlauf ausschliesslich fuer Testlaeufe. Dieser Zweig
    // existiert nur im Debug-Build; das ausgelieferte Programm hat ihn nicht.
    Paths.UseTestLocation(ArgumentValue("--data-dir"), ArgumentValue("--pipe"));
    RunMode.DryRunLogoff = args.Any(a => string.Equals(a, "--dry-run", StringComparison.OrdinalIgnoreCase));
    RunMode.TrustAnyPipeCaller = true;
}
#endif

// Ab jetzt meldet Windows dem Dienst selbst, ob die Anzeige aus ist.
DisplayWatch.Start();

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddWindowsService(options => options.ServiceName = Paths.ServiceName);
builder.Services.AddSingleton<GuardEngine>();
builder.Services.AddSingleton<TelegramSync>();
builder.Services.AddHostedService<GuardWorker>();
builder.Services.AddHostedService<PipeServer>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<TelegramSync>());

// Selbstaktualisierung nur im echten Dienstbetrieb - ein Konsolentestlauf soll
// nicht an der installierten Fassung herumtauschen.
if (runningAsService)
    builder.Services.AddHostedService<UpdateWorker>();

try
{
    builder.Build().Run();
}
catch (Exception ex)
{
    Log.Write($"Service crashed: {ex}");
    throw;
}

return 0;

#if DEBUG
string? ArgumentValue(string name)
{
    var index = Array.FindIndex(args, a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}
#endif
