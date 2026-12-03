namespace Bloxstrap.Utility
{
    /// <summary>
    /// Wipes BuffStrap's own data folder back to a first-run state. Only files the
    /// app itself created are removed: the running executable (and the folder that
    /// holds it) is left alone so the app can be reopened straight away, and no
    /// Roblox or Windows file is touched.
    /// </summary>
    public static class FactoryReset
    {
        /// <summary>Deletes BuffStrap data and returns how many entries were removed.</summary>
        public static int Clear()
        {
            string root = Paths.Base;
            if (String.IsNullOrEmpty(root) || !Directory.Exists(root))
                return 0;

            string running = Path.GetFullPath(Paths.Process);
            int removed = 0;

            foreach (string entry in Directory.EnumerateFileSystemEntries(root).ToList())
                ClearEntry(Path.GetFullPath(entry), running, ref removed);


            return removed;
        }

        private static void ClearEntry(string path, string running, ref int removed)
        {
            try
            {
                if (path.Equals(running, StringComparison.OrdinalIgnoreCase))
                    return;

                if (Directory.Exists(path))
                {
                    // If the running executable lives inside this data directory,
                    // preserve only its ancestor folders and keep clearing siblings.
                    if (running.StartsWith(path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (string child in Directory.EnumerateFileSystemEntries(path).ToList())
                            ClearEntry(Path.GetFullPath(child), running, ref removed);
                        return;
                    }

                    ClearAttributes(path);
                    Directory.Delete(path, true);
                    removed++;
                    return;
                }

                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
                removed++;
            }
            catch (Exception ex)
            {
                // Report what stayed behind so a factory reset is never silently
                // presented as complete when a file is still locked or protected.
                App.Logger?.WriteLine("FactoryReset::Clear", $"Could not remove {Path.GetFileName(path)}: {ex.GetType().Name}");
            }
        }

        private static void ClearAttributes(string directory)
        {
            try
            {
                foreach (string entry in Directory.EnumerateFileSystemEntries(directory, "*", SearchOption.AllDirectories))
                    File.SetAttributes(entry, FileAttributes.Normal);
                File.SetAttributes(directory, FileAttributes.Normal);
            }
            catch (Exception) { }
        }

        /// <summary>Starts a fresh copy of BuffStrap after a reset. The installed
        /// copy is preferred over the possibly temporary file this process was
        /// launched from, so shortcuts and the reopened app agree on the build.
        ///
        /// The new copy is started through a short delay, not immediately: this
        /// process is still exiting, and a copy that starts while the old one
        /// holds the log file is mistaken for a duplicate launch and exits
        /// silently — BuffStrap looked like it never reopened at all.</summary>
        public static bool Reopen()
        {
            try
            {
                string target = File.Exists(Paths.Application) ? Paths.Application : Paths.Process;
                var start = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c timeout /t 2 /nobreak >nul && start \"\" \"{target}\"",
                    UseShellExecute = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    WorkingDirectory = Paths.Base
                };
                Process.Start(start);
                return true;
            }
            catch (Exception ex)
            {
                App.Logger?.WriteLine("FactoryReset::Reopen", ex.GetType().Name);
                return false;
            }
        }
    }
}
