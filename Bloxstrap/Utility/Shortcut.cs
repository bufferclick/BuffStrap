using System.Windows;
using Bloxstrap.Resources;

namespace Bloxstrap.Utility
{
    internal static class Shortcut
    {
        private static GenericTriState _loadStatus = GenericTriState.Unknown;

        public static void Create(string exePath, string exeArgs, string lnkPath, string? iconPath = null)
        {
            const string LOG_IDENT = "Shortcut::Create";

            try
            {
                // A shortcut that already exists but points somewhere else is
                // worse than none: Windows Search happily launches the old
                // target (an earlier alpha, or a folder that has since been
                // deleted, which opens nothing at all). Repair it in place.
                if (File.Exists(lnkPath))
                {
                    string? currentTarget = null;
                    try
                    {
                        var existing = ShellLink.Shortcut.ReadFromFile(lnkPath);
                        currentTarget = existing.ExtraData?.EnvironmentVariableDataBlock?.TargetUnicode;
                    }
                    catch (Exception) { /* Unreadable: replace it below. */ }

                    if (String.Equals(currentTarget, exePath, StringComparison.OrdinalIgnoreCase))
                        return;

                    App.Logger.WriteLine(LOG_IDENT,
                        $"Repairing shortcut {Path.GetFileName(lnkPath)}: '{currentTarget}' -> '{exePath}'");
                    File.Delete(lnkPath);
                }

                string? directory = Path.GetDirectoryName(lnkPath);
                if (!String.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);

                ShellLink.Shortcut.CreateShortcut(exePath, exeArgs, iconPath ?? exePath, 0).WriteToFile(lnkPath);

                if (_loadStatus != GenericTriState.Successful)
                    _loadStatus = GenericTriState.Successful;
            }
            catch (FileNotFoundException ex)
            {
                App.Logger.WriteLine(LOG_IDENT, $"Failed to create a shortcut for {lnkPath}!");
                App.Logger.WriteException(LOG_IDENT, ex);

                if (_loadStatus == GenericTriState.Failed)
                    return;

                _loadStatus = GenericTriState.Failed;

                Frontend.ShowMessageBox(Strings.Dialog_CannotCreateShortcuts, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine(LOG_IDENT, $"Failed to create a shortcut for {lnkPath}: {ex.Message}");
            }
        }
    }
}
