using System.Runtime.InteropServices;

namespace Monkey.Service;

/// <summary>
/// Der Dienst fragt Windows selbst, ob die Anzeige an der Konsole aus ist.
///
/// Frueher wusste er das nur vom Anzeigeprogramm in der Benutzersitzung - also
/// von einem Programm, das dem gehoert, den Monkey begrenzen soll. Eine
/// Meldung "Bildschirm aus" hielt die Uhr an, ohne dass sie jemand pruefte.
/// Was Windows dem Dienst direkt meldet, kann aus der Sitzung heraus niemand
/// behaupten.
/// </summary>
internal static class DisplayWatch
{
    // GUID_CONSOLE_DISPLAY_STATE: 0 = aus, 1 = an, 2 = gedimmt.
    private static Guid _consoleDisplayState = new("6FE69556-704A-47A0-8F24-C28D936FDA47");

    private const uint DEVICE_NOTIFY_CALLBACK = 2;
    private const uint PBT_POWERSETTINGCHANGE = 0x8013;
    private const int Unknown = -1;

    private static int _state = Unknown;

    // Der Rueckruf muss leben, solange Windows ihn kennt - also fuer immer.
    private static DeviceNotifyCallback? _callback;
    private static IntPtr _registration;

    /// <summary>
    /// True: die Anzeige ist aus. False: sie ist an oder gedimmt. Null: Windows
    /// hat sich (noch) nicht gemeldet - dann weiss es der Dienst nicht selbst.
    /// </summary>
    public static bool? ConsoleDisplayOff => Volatile.Read(ref _state) switch
    {
        Unknown => null,
        0 => true,
        _ => false,
    };

    /// <summary>
    /// Meldet den Dienst fuer Wechsel des Anzeigezustands an. Windows ruft
    /// gleich nach der Anmeldung einmal mit dem aktuellen Stand zurueck.
    /// </summary>
    public static bool Start()
    {
        if (_registration != IntPtr.Zero) return true;

        try
        {
            _callback = OnPowerEvent;

            // Bewusst nie freigegeben: die Anmeldung gilt bis zum Prozessende.
            var recipient = Marshal.AllocHGlobal(Marshal.SizeOf<SubscribeParameters>());
            Marshal.StructureToPtr(new SubscribeParameters
            {
                Callback = Marshal.GetFunctionPointerForDelegate(_callback),
                Context = IntPtr.Zero,
            }, recipient, false);

            var error = PowerSettingRegisterNotification(
                ref _consoleDisplayState, DEVICE_NOTIFY_CALLBACK, recipient, out _registration);

            if (error != 0)
            {
                _registration = IntPtr.Zero;
                Log.Write($"Display state: Windows refused the registration (error {error}) - " +
                          "falling back to what the display program reports.");
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            Log.Write($"Display state: registration failed ({ex.Message}) - " +
                      "falling back to what the display program reports.");
            return false;
        }
    }

    private static uint OnPowerEvent(IntPtr context, uint type, IntPtr setting)
    {
        try
        {
            if (type != PBT_POWERSETTINGCHANGE || setting == IntPtr.Zero) return 0;

            var header = Marshal.PtrToStructure<PowerBroadcastSetting>(setting);
            if (header.PowerSetting != _consoleDisplayState || header.DataLength < 1) return 0;

            var data = setting + Marshal.OffsetOf<PowerBroadcastSetting>(nameof(PowerBroadcastSetting.Data)).ToInt32();
            var value = header.DataLength >= 4 ? Marshal.ReadInt32(data) : Marshal.ReadByte(data);

            var previous = Interlocked.Exchange(ref _state, value);
            if (previous == Unknown)
                Log.Write($"Display state: Windows reports the console display as {(value == 0 ? "off" : "on")}.");
        }
        catch (Exception)
        {
            // Ein Rueckruf aus Windows darf nie eine Ausnahme nach draussen tragen.
        }

        return 0;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint DeviceNotifyCallback(IntPtr context, uint type, IntPtr setting);

    [StructLayout(LayoutKind.Sequential)]
    private struct SubscribeParameters
    {
        public IntPtr Callback;
        public IntPtr Context;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PowerBroadcastSetting
    {
        public Guid PowerSetting;
        public uint DataLength;
        public byte Data;
    }

    [DllImport("powrprof.dll")]
    private static extern uint PowerSettingRegisterNotification(
        ref Guid settingGuid, uint flags, IntPtr recipient, out IntPtr registrationHandle);
}
