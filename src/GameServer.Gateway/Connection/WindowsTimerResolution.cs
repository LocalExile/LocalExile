using System.Runtime.InteropServices;

/// <summary>Windows ends every timer wait on its clock tick, 15.6 ms unless a process asks for a finer one, so the
/// Gateway's 33 ms frames went out 31 or 47 ms apart and a lockstep frame end up to a tick late (07 §6). While a player is
/// in game the Gateway asks for 1 ms. Every launcher starts it without a window, and Windows 11 applies EcoQoS and
/// ignores
/// a hidden process's timer request unless the process opts out of power throttling, so it does that too. Elsewhere
/// nothing
/// changes.</summary>
public static class WindowsTimerResolution
{
    // Held per connection in game (InGame); the request and the opt-out stand while any is held. Windows drops both when
    // the process ends, so a killed Gateway leaves nothing behind.
    static readonly object Gate = new();
    static int holders;
    static bool told;

    public static void Acquire()
    {
        if (!OperatingSystem.IsWindows()) return;
        lock (Gate)
        {
            if (holders++ > 0) return;
            // Opt out of EcoQoS (ExecutionSpeed) and hidden-process timer throttling (IgnoreTimerResolution).
            // Windows 10 does not recognize IgnoreTimerResolution (0x4); fall back to ExecutionSpeed (0x1) alone.
            bool optedOut = Throttle(ExecutionSpeed | IgnoreTimerResolution);
            uint applied = optedOut ? ExecutionSpeed | IgnoreTimerResolution : 0u;
            int firstError = optedOut ? 0 : Marshal.GetLastWin32Error();
            int fallbackError = 0;
            if (!optedOut)
            {
                optedOut = Throttle(ExecutionSpeed);
                if (optedOut) applied = ExecutionSpeed;
                else fallbackError = Marshal.GetLastWin32Error();
            }
            bool granted = timeBeginPeriod(1) == 0;
            if ((applied != (ExecutionSpeed | IgnoreTimerResolution) || !granted) && !told)
            {
                told = true;
                string throttling = applied switch
                {
                    ExecutionSpeed | IgnoreTimerResolution => "power throttling opt-out (EcoQoS + timer)",
                    ExecutionSpeed =>
                        $"power throttling opt-out (EcoQoS only; combined flag refused, error {firstError})",
                    _ => "power throttling opt-out refused "
                        + $"(combined error {firstError}, EcoQoS error {fallbackError})",
                };
                Console.WriteLine($"[gateway] timer resolution: {(granted ? "1 ms" : "1 ms refused")}, {throttling}");
            }
        }
    }

    public static void Release()
    {
        if (!OperatingSystem.IsWindows()) return;
        lock (Gate)
        {
            if (holders == 0 || --holders > 0) return;
            timeEndPeriod(1);
            Throttle(0u);
        }
    }

    // Opt out of every flag in controlMask (StateMask = 0); controlMask = 0 hands control back to Windows.
    static bool Throttle(uint controlMask)
    {
        var state = new PowerThrottlingState
        {
            Version = 1,
            ControlMask = controlMask,
            StateMask = 0u,
        };
        return SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling, ref state, (uint)Marshal.SizeOf<PowerThrottlingState>());
    }

    const int ProcessPowerThrottling = 4;
    const uint ExecutionSpeed = 0x1;
    const uint IgnoreTimerResolution = 0x4;

    [StructLayout(LayoutKind.Sequential)]
    struct PowerThrottlingState
    {
        public uint Version, ControlMask, StateMask;
    }

    [DllImport("winmm")] static extern uint timeBeginPeriod(uint period);
    [DllImport("winmm")] static extern uint timeEndPeriod(uint period);
    [DllImport("kernel32", SetLastError = true)] static extern bool SetProcessInformation(nint process, int kind, ref PowerThrottlingState state, uint size);
    [DllImport("kernel32")] static extern nint GetCurrentProcess();
}
