namespace Bloxstrap.Enums
{
    /// <summary>How a theme background image is placed inside a window.</summary>
    public enum BackgroundFit
    {
        /// <summary>Scale until the window is covered; edges may be cropped, positioned by the focus point.</summary>
        Cover,

        /// <summary>Scale until the whole image is visible; the theme backdrop fills any remaining space.</summary>
        Fit
    }
}
