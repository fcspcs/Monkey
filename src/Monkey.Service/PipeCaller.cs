using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;

namespace Monkey.Service;

/// <summary>
/// Wer am anderen Ende der Pipe sitzt - von Windows erfragt, nicht aus der
/// Anfrage gelesen. Die Pipe steht jedem angemeldeten Benutzer offen, und was
/// in einer Anfrage steht, kann jedes Programm hineinschreiben. Sitzung und
/// Programmdatei des Aufrufers dagegen legt das System fest.
/// </summary>
internal readonly record struct PipeCaller(int? SessionId, string? ImagePath)
{
    /// <summary>So heisst das Anzeigeprogramm im Programmordner.</summary>
    private const string AgentFileName = "MonkeyAgent.exe";

    public static PipeCaller From(NamedPipeServerStream pipe)
    {
        try
        {
            var handle = pipe.SafePipeHandle;

            int? session = GetNamedPipeClientSessionId(handle, out var sessionId) ? (int)sessionId : null;
            var image = GetNamedPipeClientProcessId(handle, out var processId) ? ImagePathOf(processId) : null;

            return new PipeCaller(session, image);
        }
        catch (Exception)
        {
            // Unbekannt heisst: nicht ausgewiesen. Die Anfrage wird trotzdem
            // beantwortet, nur glaubt ihr der Dienst nichts ueber den Bildschirm.
            return default;
        }
    }

    /// <summary>
    /// Ist der Aufrufer das installierte Anzeigeprogramm? Der Programmordner
    /// ist per ACL so abgedichtet, dass nur SYSTEM dort schreibt - was von dort
    /// laeuft, hat der Installer oder das signierte Update hingelegt. Nach
    /// einem Update laeuft der alte Agent noch kurz unter einem Beiseite-Namen
    /// weiter (MonkeyAgent.exe.xyz.old); auch der zaehlt.
    /// </summary>
    public bool IsInstalledAgent(string? programDir) => IsAgentImage(ImagePath, programDir);

    internal static bool IsAgentImage(string? imagePath, string? programDir)
    {
        if (string.IsNullOrWhiteSpace(imagePath) || string.IsNullOrWhiteSpace(programDir)) return false;

        try
        {
            var image = Path.GetFullPath(imagePath);
            var directory = Path.GetDirectoryName(image);
            if (directory is null) return false;

            return SameDirectory(directory, programDir)
                   && Path.GetFileName(image).StartsWith(AgentFileName, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool SameDirectory(string a, string b) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
            StringComparison.OrdinalIgnoreCase);

    private static string? ImagePathOf(uint processId)
    {
        const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        var process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
        if (process == IntPtr.Zero) return null;

        try
        {
            var buffer = new StringBuilder(1024);
            var size = (uint)buffer.Capacity;
            return QueryFullProcessImageNameW(process, 0, buffer, ref size) ? buffer.ToString(0, (int)size) : null;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(
        Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint clientProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientSessionId(
        Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint clientSessionId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags,
        StringBuilder exeName, ref uint size);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
