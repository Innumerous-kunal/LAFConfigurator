using System;
using System.Runtime.InteropServices;

namespace LAFConfigurator.Services.Infrastructure
{
    /// <summary>
    /// Keeps Windows awake for the duration of a long generation run so the machine does not go
    /// to sleep mid-build. A sleep in the middle of a live SolidWorks/PDM COM operation (a rebuild,
    /// a save, a check-in) can drop the COM session and corrupt or abort the run - one overnight run
    /// only survived because it happened to sleep at PHASE 5. Wrap the whole run:
    ///
    ///     using (SystemSleep.KeepAwake("NKP generation")) { ...the run... }
    ///
    /// Disposing restores normal power behaviour. Fully best-effort: if the Win32 call is
    /// unavailable or fails, it logs and the run proceeds exactly as before.
    ///
    /// NOTE: SetThreadExecutionState applies to the CALLING THREAD and holds until that thread
    /// resets it or exits - so KeepAwake must be entered and disposed on the SAME thread that runs
    /// the generation (it is: GenerationService.Execute runs the whole run on its worker thread).
    /// </summary>
    public sealed class SystemSleep : IDisposable
    {
        [Flags]
        private enum EXECUTION_STATE : uint
        {
            ES_CONTINUOUS = 0x80000000,
            ES_SYSTEM_REQUIRED = 0x00000001,
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern EXECUTION_STATE SetThreadExecutionState(EXECUTION_STATE esFlags);

        private bool _released;

        private SystemSleep() { }

        /// <summary>Prevents system sleep until the returned handle is disposed.</summary>
        public static SystemSleep KeepAwake(string why)
        {
            try
            {
                // ES_CONTINUOUS makes the flag STICK until reset (not just push one timer back);
                // ES_SYSTEM_REQUIRED keeps the machine awake. The display is deliberately NOT
                // held on (ES_DISPLAY_REQUIRED) - a hidden run does not need the monitor awake.
                SetThreadExecutionState(
                    EXECUTION_STATE.ES_CONTINUOUS | EXECUTION_STATE.ES_SYSTEM_REQUIRED);

                LoggerService.Log("SystemSleep",
                    $"System sleep prevented for the duration of: {why}.");
            }
            catch (Exception ex)
            {
                LoggerService.Warning("SystemSleep",
                    "Could not prevent system sleep (the run will proceed; avoid letting the PC " +
                    "sleep mid-run): " + ex.Message);
            }

            return new SystemSleep();
        }

        public void Dispose()
        {
            if (_released)
                return;
            _released = true;

            try
            {
                // Clear our request - normal power/idle behaviour resumes.
                SetThreadExecutionState(EXECUTION_STATE.ES_CONTINUOUS);
                LoggerService.Log("SystemSleep", "Normal system sleep behaviour restored.");
            }
            catch (Exception ex)
            {
                LoggerService.Warning("SystemSleep",
                    "Could not restore normal sleep behaviour: " + ex.Message);
            }
        }
    }
}
