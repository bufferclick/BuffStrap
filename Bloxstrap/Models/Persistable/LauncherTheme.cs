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

        /// <summary>Buttons, highlights and the accent every window is painted with.</summary>
        public string AccentColor { get; set; } = "#A34D54";

        /// <summary>Two colours for a button gradient; both empty means a flat accent.</summary>
        public string? ButtonStartColor { get; set; }
        public string? ButtonEndColor { get; set; }
        public double ButtonGradientAngle { get; set; } = 45;

        /// <summary>Background of settings panels and dialogs.</summary>
        public string? PanelColor { get; set; }
        /// <summary>Panel opacity (0 = fully transparent "liquid glass", 1 = solid).</summary>
        public double PanelOpacity { get; set; } = 1;

        /// <summary>Primary text colour; empty keeps the light/dark default.</summary>
        public string? TextColor { get; set; }

        /// <summary>Optional two-stop backdrop gradient, used when no image is selected.</summary>
        public string? BackgroundStartColor { get; set; }
        public string? BackgroundEndColor { get; set; }
        public double BackgroundGradientAngle { get; set; } = 45;

        public string? BackgroundImage { get; set; }
        /// <summary>Normalized focal point for cover-cropped background images.</summary>
        public double BackgroundFocusX { get; set; } = 0.5;
        public double BackgroundFocusY { get; set; } = 0.5;
        /// <summary>"Cover" fills the window (focus point chooses the crop);
        /// "Fit" shows the entire image and lets the backdrop fill the rest.</summary>
        public string BackgroundFit { get; set; } = "Cover";
        /// <summary>Extra scale applied after the fit calculation (1 = exact fit).</summary>
        public double BackgroundZoom { get; set; } = 1;
        public double BackgroundOpacity { get; set; } = 0.35;
        /// <summary>Optional looping soundtrack selected for this theme.</summary>
        public string? ThemeSongPath { get; set; }
        /// <summary>The song's original file name, shown in the editor and kept on export.</summary>
        public string? ThemeSongFileName { get; set; }
        public string? ThemeSongExtension { get; set; }
        public string? ThemeSongData { get; set; }
        public string? IconPath { get; set; }
        public string? FontFamily { get; set; }
        public string? FontPath { get; set; }

        public string? BackgroundData { get; set; }
        public string? IconData { get; set; }
        public string? FontData { get; set; }

        public LauncherTheme Clone() => (LauncherTheme)MemberwiseClone();
    }
}
