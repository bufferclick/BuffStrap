using System.Runtime.InteropServices;
using System.Text;

namespace Bloxstrap.Utility
{
    /// <summary>
    /// Optional owner-facing debug console for alpha builds. It deliberately writes
    /// diagnostic messages and control/event metadata, never typed text or control values.
    /// </summary>
    internal static class DebugConsole
    {
        private static readonly object Sync = new();
        private static bool _started;
        private static StreamWriter? _sessionLog;
        private static string? _sessionLogName;
        private static string? _sessionLogDisplayPath;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AllocConsole();

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetConsoleTitle(string title);

        public static bool IsStarted
        {
            get { lock (Sync) return _started; }
        }

        public static bool Start()
        {
            if (!App.IsPreReleaseBuild)
                return false;

            lock (Sync)
            {
                if (_started)
                    return true;

                if (!AllocConsole())
                    return false;

                SetConsoleTitle("debug mode");
                Console.OutputEncoding = Encoding.UTF8;
                Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), Encoding.UTF8) { AutoFlush = true });
                Console.SetError(new StreamWriter(Console.OpenStandardError(), Encoding.UTF8) { AutoFlush = true });

                try
                {
                    Directory.CreateDirectory(Paths.Logs);
                    _sessionLogName = $"DebugMode_{DateTime.UtcNow:yyyyMMdd'T'HHmmss'Z'}_{Environment.ProcessId}.log";
                    string logPath = Path.Combine(Paths.Logs, _sessionLogName);
                    string profile = Paths.UserProfile;
                    _sessionLogDisplayPath = String.IsNullOrEmpty(profile)
                        ? logPath
                        : logPath.Replace(profile, "%UserProfile%", StringComparison.OrdinalIgnoreCase);
                    _sessionLog = new StreamWriter(logPath, append: false, Encoding.UTF8) { AutoFlush = true };
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    Console.WriteLine($"[DebugMode] Could not create session log file: {ex.GetType().Name}");
                }

                _started = true;
            }

            WriteLine("[DebugMode] Debug console enabled by the alpha-only Alt+D → Global Settings gesture.");
            WriteLine($"[DebugMode] Session log: {_sessionLogDisplayPath ?? _sessionLogName ?? "unavailable"}");
            WriteLine("[DebugMode] Diagnostics include app logs and UI event metadata. Typed text and control values are not captured.");
            foreach (string line in App.Logger.GetHistorySnapshot())
                WriteLine(line);

            return true;
        }

        public static void WriteLine(string message)
        {
            lock (Sync)
            {
                if (!_started)
                    return;

                message = Logger.RedactSecrets(message);
                string entry = $"{DateTime.UtcNow:O} {message}";
                try { Console.WriteLine(entry); }
                catch (IOException) { }
                catch (ObjectDisposedException) { }

                try { _sessionLog?.WriteLine(entry); }
                catch (IOException) { }
                catch (ObjectDisposedException) { }
            }
        }
    }
}
