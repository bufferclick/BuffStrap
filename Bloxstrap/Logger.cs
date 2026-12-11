namespace Bloxstrap
{
    // https://stackoverflow.com/a/53873141/11852173

    public class Logger
    {
        private readonly SemaphoreSlim _semaphore = new(1, 1);
        private readonly object _historyLock = new();
        private FileStream? _filestream;

        public readonly List<string> History = new();
        public bool Initialized = false;
        public bool NoWriteMode = false;
        public string? FileLocation;

        public string AsDocument
        {
            get
            {
                lock (_historyLock)
                    return String.Join('\n', History);
            }
        }

        internal string[] GetHistorySnapshot()
        {
            lock (_historyLock)
                return History.ToArray();
        }

        public void Initialize(bool useTempDir = false)
        {
            const string LOG_IDENT = "Logger::Initialize";

            string directory = useTempDir ? Path.Combine(Paths.TempLogs) : Path.Combine(Paths.Base, "Logs");
            string timestamp = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'");
            // A freshly started updater can launch the new process in the same second.
            // Give each process its own log so that upgrade restarts are not mistaken for duplicates.
            string filename = $"{App.ProjectName}_{timestamp}_{Environment.ProcessId}.log";
            string location = Path.Combine(directory, filename);

            WriteLine(LOG_IDENT, $"Initializing at {location}");

            if (Initialized)
            {
                WriteLine(LOG_IDENT, "Failed to initialize because logger is already initialized");
                return;
            }

            Directory.CreateDirectory(directory);

            if (File.Exists(location))
            {
                WriteLine(LOG_IDENT, "Failed to initialize because log file already exists");
                return;
            }

            try
            {
                _filestream = File.Open(location, FileMode.Create, FileAccess.Write, FileShare.Read);
            }
            catch (IOException)
            {
                WriteLine(LOG_IDENT, "Failed to initialize because log file already exists");
                return;
            }
            catch (UnauthorizedAccessException)
            {
                if (NoWriteMode)
                    return;

                WriteLine(LOG_IDENT, $"Failed to initialize because Bloxstrap cannot write to {directory}");

                Frontend.ShowMessageBox(
                    String.Format(Strings.Logger_NoWriteMode, directory), 
                    System.Windows.MessageBoxImage.Warning, 
                    System.Windows.MessageBoxButton.OK
                );

                NoWriteMode = true;

                return;
            }
            

            Initialized = true;

            if (History.Count > 0)
                WriteToLog(string.Join("\r\n", History));

            WriteLine(LOG_IDENT, "Finished initializing!");

            FileLocation = location;

            // clean up any logs older than a week
            if (Paths.Initialized && Directory.Exists(Paths.Logs))
            {
                foreach (FileInfo log in new DirectoryInfo(Paths.Logs).GetFiles())
                {
                    if (log.LastWriteTimeUtc.AddDays(7) > DateTime.UtcNow)
                        continue;

                    WriteLine(LOG_IDENT, $"Cleaning up old log file '{log.Name}'");

                    try
                    {
                       log.Delete();
                    }
                    catch (Exception ex)
                    {
                        WriteLine(LOG_IDENT, "Failed to delete log!");
                        WriteException(LOG_IDENT, ex);
                    }
                }
            }
        }

        // Defense in depth for recognizable Roblox credentials if a future
        // caller accidentally logs a URI or an HTTP header. Avoid logging the
        // request in the first place; redaction cannot recognize every secret.
        internal static string RedactSecrets(string message)
        {
            message = Regex.Replace(message, @"(?i)(gameinfo(?:%3a|:))[^+\s\""']+", "$1[redacted]");
            message = Regex.Replace(message, @"(?i)(\.ROBLOSECURITY(?:%3d|=|[\""'\s:]+))[^;\s,\""']+", "$1[redacted]");
            message = Regex.Replace(message, @"(?i)((?:rbx-authentication-ticket|x-csrf-token)(?:%3a|[\""'\s:=])+)[^;\s,\""']+", "$1[redacted]");
            return Regex.Replace(message, @"(?i)_\|WARNING:-DO-NOT-SHARE-THIS[^\s\""';]*", "[redacted Roblox session]");
        }

        private void WriteLine(string message)
        {
            message = RedactSecrets(message);
            string timestamp = DateTime.UtcNow.ToString("s") + "Z";
            string outcon = $"{timestamp} {message}";
            string outlog = outcon.Replace(Paths.UserProfile, "%UserProfile%", StringComparison.InvariantCultureIgnoreCase);

            Debug.WriteLine(outcon);
            WriteToLog(outlog);

            lock (_historyLock)
                History.Add(outlog);
            Utility.DebugConsole.WriteLine(outlog);
        }

        public void WriteLine(string identifier, string message) => WriteLine($"[{identifier}] {message}");

        public void WriteException(string identifier, Exception ex)
        {
            Thread.CurrentThread.CurrentUICulture = CultureInfo.InvariantCulture;

            string hresult = "0x" + ex.HResult.ToString("X8");

            WriteLine($"[{identifier}] ({hresult}) {ex}");

            Thread.CurrentThread.CurrentUICulture = Locale.CurrentCulture;
        }

        private async void WriteToLog(string message)
        {
            if (!Initialized)
                return;

            try
            {
                await _semaphore.WaitAsync();
                await _filestream!.WriteAsync(Encoding.UTF8.GetBytes($"{message}\r\n"));

                _ = _filestream.FlushAsync();
            }
            finally
            {
                _semaphore.Release();
            }
        }
    }
}
