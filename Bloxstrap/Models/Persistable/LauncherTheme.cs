namespace Bloxstrap.Models.Persistable
{
    /// <summary>
    /// A saved launcher appearance. Local themes point at files on this PC; the
    /// *Data fields are only filled while exporting or importing, so a shared
    /// .buffstrap file carries its artwork with it.
    /// </summary>
    public class LauncherTheme
    {
        public string Name { get; set; } = "New theme";
        public string AccentColor { get; set; } = "#FF4D68";
        public string? BackgroundImage { get; set; }
        public double BackgroundOpacity { get; set; } = 0.35;
        public string? IconPath { get; set; }
        public string? FontFamily { get; set; }
        public string? FontPath { get; set; }

        public string? BackgroundData { get; set; }
        public string? IconData { get; set; }
        public string? FontData { get; set; }

        public LauncherTheme Clone() => (LauncherTheme)MemberwiseClone();
    }
}
