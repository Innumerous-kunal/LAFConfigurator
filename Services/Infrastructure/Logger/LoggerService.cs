using System;
using System.Diagnostics;
using System.IO;

namespace LAFConfigurator.Services.Infrastructure
{
    public enum LogLevel
    {
        Info,
        Success,
        Warning,
        Error,
        Debug
    }

    public static class LoggerService
    {
        private static readonly object _lock = new object();

        /// <summary>
        /// When false (the default), <see cref="Debug"/> messages are dropped so the
        /// log stays short: banners, module headers, summaries, warnings and errors
        /// only. Flip to true (e.g. from a debug switch) to get every per-item line -
        /// individual inserts, mates, bolts - back again. Nothing is lost, just gated.
        /// </summary>
        public static bool Verbose { get; set; } = false;

        private static readonly string LogFolder =
            Path.Combine(
                AppDomain.CurrentDomain.BaseDirectory,
                "Logs");

        // The current log file's stamp. Fixed per RUN so each generation gets its OWN file
        // (Logs\yyyy-MM-dd_HH-mm-ss.log next to the exe) instead of every run sharing one
        // per-day file. Defaults to the process-start time, so anything logged before the
        // first run (app startup, config loading for the vial list) still has a home.
        private static string _runStamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");

        // True once the first run has begun. The FIRST BeginRunLog keeps the current (startup)
        // file so the settings/vial-load preamble and the run are ONE file; only LATER runs in
        // the same session start a fresh file. Without this, one launch + one run left TWO files
        // (a stray startup log plus the run log).
        private static bool _runStarted;

        private static string LogFile =>
            Path.Combine(
                LogFolder,
                _runStamp + ".log");

        /// <summary>Full path to the CURRENT log file, for showing to the user.</summary>
        public static string CurrentLogFile => LogFile;

        public static event Action<LogLevel, string, string> LogAdded;

        static LoggerService()
        {
            Directory.CreateDirectory(LogFolder);
        }

        /// <summary>
        /// Starts a NEW log file for a run, named with the current date AND time
        /// (Logs\yyyy-MM-dd_HH-mm-ss.log, in the folder next to the exe). Call this at the very
        /// start of a generation so each run is its own file rather than appended to a shared
        /// per-day log. Returns the new file's full path.
        /// </summary>
        public static string BeginRunLog()
        {
            lock (_lock)
            {
                // First run of the session: keep the startup file (fold the preamble into the run).
                // Subsequent runs: start a new timestamped file so each run is separate.
                if (_runStarted)
                    _runStamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");

                _runStarted = true;
                Directory.CreateDirectory(LogFolder);
                return LogFile;
            }
        }

        public static void Info(
            string module,
            string message)
        {
            Write(
                LogLevel.Info,
                module,
                message);
        }

        public static void Success(
            string module,
            string message)
        {
            Write(
                LogLevel.Success,
                module,
                message);
        }

        public static void Warning(
            string module,
            string message)
        {
            Write(
                LogLevel.Warning,
                module,
                message);
        }

        public static void Debug(
            string module,
            string message)
        {
            Write(
                LogLevel.Debug,
                module,
                message);
        }

        public static void Error(
            string module,
            Exception ex)
        {
            Write(
                LogLevel.Error,
                module,
                ex.ToString());
        }

        /// <summary>
        /// An error that is a DATA problem, not a fault in the program: a wrong path in
        /// the workbook, a missing file. There is no exception and no stack trace worth
        /// printing - the message itself has to say what to correct.
        /// </summary>
        public static void Error(
            string module,
            string message)
        {
            Write(
                LogLevel.Error,
                module,
                message);
        }

        public static void Log(string message)
        {
            Write(
                LogLevel.Info,
                "Application",
                message);
        }

        public static void Log(string module, string message)
        {
            Write(
                LogLevel.Info,
                module,
                message);
        }

        /// <summary>
        /// Writes a big banner so a section is instantly visible when scrolling a
        /// long log. Use for the run's major steps; ordinary progress stays on
        /// single lines. <paramref name="subtitle"/> is optional detail (a sheet
        /// name, a part code) shown under the title.
        /// </summary>
        public static void Section(
            string module,
            string title,
            string subtitle = null)
        {
            string line = "===== " + (title ?? string.Empty).ToUpperInvariant();

            if (!string.IsNullOrWhiteSpace(subtitle))
                line += "  -  " + subtitle;

            line += " =====";

            Write(LogLevel.Info, module, line);
        }

        /// <summary>
        /// A lighter divider for sub-sections inside a section (one module, one
        /// variant). Visible when scrolling, but does not compete with Section.
        /// </summary>
        public static void SubSection(
            string module,
            string title)
        {
            Write(LogLevel.Info, module,
                "----- " + (title ?? string.Empty));
        }

        private static void Write(
            LogLevel level,
            string module,
            string message)
        {
            // Per-item detail is logged at Debug and dropped unless Verbose is on, so
            // the default log stays to the essentials without deleting the call sites.
            if (level == LogLevel.Debug && !Verbose)
                return;

            string line =
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} " +
                $"[{level}] " +
                $"[{module}] " +
                $"{message}";

            lock (_lock)
            {
                File.AppendAllText(
                    LogFile,
                    line + Environment.NewLine);
            }

            System.Diagnostics.Debug.WriteLine(line);

            LogAdded?.Invoke(
                level,
                module,
                message);
        }

        public static void ClearTodayLog()
        {
            if (File.Exists(LogFile))
            {
                File.Delete(LogFile);
            }
        }
    }
}