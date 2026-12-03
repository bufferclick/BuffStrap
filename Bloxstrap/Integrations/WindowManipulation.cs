using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;
using System.Windows.Forms;
using System.Drawing;
using Windows.Win32.UI.Accessibility;

namespace Bloxstrap.Integrations
{
    public class WindowManipulation
    {
        private WINEVENTPROC? _setTitleHook;

        private HWND _hWnd;
        private readonly long _windowHandle;
        private uint _robloxPID;

        public WindowManipulation(long windowHandle, long robloxProcessId)
        {
            const string LOG_IDENT = "WindowManipulation";

            App.Logger.WriteLine(LOG_IDENT, $"Got window handle as {windowHandle}");
            _hWnd = (HWND)(IntPtr)windowHandle; // amazing
            _windowHandle = windowHandle;
            _robloxPID = (uint)robloxProcessId;
        }

        public void Start()
        {
            if (App.Settings.Prop.FakeBorderlessFullscreen)
                FakeBorderless();
            else if (App.Settings.Prop.EnableStretchResolution)
                EnforceStretchResolution();

            // we check for changes in the function, so we can safely call it here
            ApplyWindowModifications();
        }

        /// <summary>
        /// Called about once a second by the watcher for as long as Roblox
        /// runs. Stretch resolution cannot be a one-shot resize: the client
        /// chooses its own window size (and often fullscreen) while it is
        /// still loading, after a single early resize has already happened.
        /// </summary>
        public void MaintainStretchResolution()
        {
            if (App.Settings.Prop.FakeBorderlessFullscreen)
                return;

            if (App.Settings.Prop.EnableStretchResolution)
                EnforceStretchResolution();
        }

        private const int WsCaption = 0x00C00000;
        private const int WsThickFrame = 0x00040000;
        private const int WsMinimizeBox = 0x00020000;
        private const int WsMaximizeBox = 0x00010000;
        private const int WsSysMenu = 0x00080000;
        private const int GwlStyle = -16;

        /// <summary>
        /// Built-in stretch resolution, the way tools that actually work do
        /// it:
        ///
        /// 1. Roblox renders at its window's client size when windowed, and
        ///    at the desktop resolution when fullscreen. In fullscreen the
        ///    window is captionless and covers the monitor, and an outside
        ///    resize is ignored — so a fullscreen client is first taken back
        ///    to a normal window (style swap + SetWindowPos, no key presses),
        ///    exactly how multi-client managers grid alt windows.
        /// 2. The window is then sized so its CLIENT area is the chosen
        ///    resolution (1080x1080 renders at 1080x1080, not 1080 minus the
        ///    title bar), centred on the monitor the window is on.
        /// 3. The watcher keeps calling this, so when the client re-asserts
        ///    its own size during loading, the stretch is reapplied.
        ///
        /// The Windows display mode is never touched: the desktop, taskbar
        /// and other apps keep the monitor's real resolution.
        /// </summary>
        private void EnforceStretchResolution()
        {
            const string LOG_IDENT = "WindowManipulation::StretchResolution";

            int targetWidth = Math.Clamp(App.Settings.Prop.StretchResolutionWidth, 200, 7680);
            int targetHeight = Math.Clamp(App.Settings.Prop.StretchResolutionHeight, 200, 7680);

            try
            {
                if (_windowHandle == 0)
                    return;

                Screen screen = Screen.FromHandle((IntPtr)_windowHandle) ?? Screen.PrimaryScreen!;
                Rectangle bounds = screen.Bounds;

                if (!PInvoke.GetWindowRect(_hWnd, out RECT rect))
                    return;

                int outerWidth = rect.right - rect.left;
                int outerHeight = rect.bottom - rect.top;
                if (outerWidth <= 0 || outerHeight <= 0)
                    return;

                int style = PInvoke.GetWindowLong(_hWnd, (WINDOW_LONG_PTR_INDEX)GwlStyle);
                bool hasCaption = (style & WsCaption) == WsCaption;
                bool coversScreen = outerWidth >= bounds.Width && outerHeight >= bounds.Height;

                if (coversScreen && !hasCaption)
                {
                    // Fullscreen (or borderless covering the monitor): give
                    // the window its frame back, then size it like any window.
                    style |= WsCaption | WsThickFrame | WsMinimizeBox | WsMaximizeBox | WsSysMenu;
                    PInvoke.SetWindowLong(_hWnd, (WINDOW_LONG_PTR_INDEX)GwlStyle, style);

                    if (PInvoke.IsZoomed(_hWnd))
                        PInvoke.ShowWindow(_hWnd, SHOW_WINDOW_CMD.SW_RESTORE);

                    App.Logger.WriteLine(LOG_IDENT, "Roblox was fullscreen; returned it to a window to apply stretch resolution.");
                    SizeAndCentre(bounds, targetWidth, targetHeight, frameWidth: 16, frameHeight: 39);
                    return;
                }

                if (PInvoke.IsZoomed(_hWnd))
                {
                    // A maximized window ignores sizing; the next pass sizes it.
                    PInvoke.ShowWindow(_hWnd, SHOW_WINDOW_CMD.SW_RESTORE);
                    return;
                }

                // Compensate for the window frame so the rendered client area
                // is exactly the requested resolution.
                int frameWidth = 0;
                int frameHeight = 0;
                if (PInvoke.GetClientRect(_hWnd, out RECT client) && client.right > 0 && client.bottom > 0)
                {
                    frameWidth = Math.Max(0, outerWidth - client.right);
                    frameHeight = Math.Max(0, outerHeight - client.bottom);

                    if (Math.Abs(client.right - targetWidth) <= 2 && Math.Abs(client.bottom - targetHeight) <= 2)
                        return; // Already at the stretch resolution.
                }

                SizeAndCentre(bounds, targetWidth, targetHeight, frameWidth, frameHeight);
            }
            catch (Exception ex)
            {
                App.Logger.WriteLine(LOG_IDENT, $"Could not apply stretch resolution: {ex.Message}");
            }
        }

        private void SizeAndCentre(Rectangle bounds, int targetWidth, int targetHeight, int frameWidth, int frameHeight)
        {
            const string LOG_IDENT = "WindowManipulation::StretchResolution";

            int width = targetWidth + frameWidth;
            int height = targetHeight + frameHeight;
            int x = bounds.Left + Math.Max(0, (bounds.Width - width) / 2);
            int y = bounds.Top + Math.Max(0, (bounds.Height - height) / 2);

            bool ok = PInvoke.SetWindowPos(
                _hWnd, (HWND)IntPtr.Zero, x, y, width, height,
                SET_WINDOW_POS_FLAGS.SWP_FRAMECHANGED | SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW);

            App.Logger.WriteLine(LOG_IDENT, ok
                ? $"Roblox client area set to {targetWidth}x{targetHeight} (window {width}x{height} at {x},{y}; display stays {bounds.Width}x{bounds.Height})"
                : $"SetWindowPos failed for {targetWidth}x{targetHeight}");
        }

        private void FakeBorderless()
        {
            const string LOG_IDENT = "WindowManipulation::BorderlessFullscreen";
            App.Logger.WriteLine(LOG_IDENT, "Setting Roblox to borderless fullscreen");

            const int GWLSTYLE = -16;

            int style = PInvoke.GetWindowLong(_hWnd, (WINDOW_LONG_PTR_INDEX)GWLSTYLE);

            const int WS_CAPTION = 0x00C00000;
            const int WS_THICKFRAME = 0x00040000;
            const int WS_MINIMIZEBOX = 0x00020000;
            const int WS_MAXIMIZEBOX = 0x00010000;
            const int WS_SYSMENU = 0x00080000;

            style &= ~WS_CAPTION;
            style &= ~WS_THICKFRAME;
            style &= ~WS_MINIMIZEBOX;
            style &= ~WS_MAXIMIZEBOX;
            style &= ~WS_SYSMENU;

            Rectangle resolution = Screen.PrimaryScreen.Bounds;

            PInvoke.SetWindowLong((HWND)_hWnd, (WINDOW_LONG_PTR_INDEX)GWLSTYLE, style);

            // hack or else it'll still be exclusive
            PInvoke.SetWindowPos((HWND)_hWnd, (HWND)IntPtr.Zero, 0, 0, resolution.Width, resolution.Height + 1, SET_WINDOW_POS_FLAGS.SWP_FRAMECHANGED | SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW);
        }

        private void ApplyWindowModifications()
        {
            const string LOG_IDENT = "WindowManipulation::ApplyWindowModifications";
            const int WINEVENT_OUTOFCONTEXT = 0x0;
            const int EVENT_OBJECT_NAMECHANGE = 0x800C;
            const int WM_SETICON = 0x0080;

            App.Logger.WriteLine(LOG_IDENT, "Applying window modifications");

            _setTitleHook = new(SetWindowTitleHook);

            // icon
            App.Logger.WriteLine(LOG_IDENT, "Setting Roblox icon");
            RobloxIcon robloxIcon = App.Settings.Prop.RobloxIcon;
            if (robloxIcon != RobloxIcon.IconDefault)
                using (var icon = robloxIcon.GetIcon())
                {
                    IntPtr hIconCopy = PInvoke.CopyIcon((HICON)icon.Handle); // copy the icon so its under Roblox
                    PInvoke.SendMessage(_hWnd, WM_SETICON, 0, hIconCopy);
                }


            // title
            App.Logger.WriteLine(LOG_IDENT, "Setting Roblox title");
            string robloxTitle = App.Settings.Prop.RobloxTitle;
            if (robloxTitle != "Roblox")
            {
                PInvoke.SetWindowText(_hWnd, robloxTitle);

                // because (Internal) exists Roblox will reset the title after couple of seconds
                App.Current.Dispatcher.Invoke(() => PInvoke.SetWinEventHook(EVENT_OBJECT_NAMECHANGE, EVENT_OBJECT_NAMECHANGE, null, _setTitleHook, _robloxPID, 0, WINEVENT_OUTOFCONTEXT));
            }
        }

        private void SetWindowTitleHook(HWINEVENTHOOK hWinEventHook, uint iEvent, HWND hWnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
        {
            const string LOG_IDENT = "WindowManipulation::SetWindowTitleHook";
            string robloxTitle = App.Settings.Prop.RobloxTitle;
            string newRobloxTitle = robloxTitle;

            Span<char> titleBuffer = new char[256];
            PInvoke.GetWindowText(_hWnd, titleBuffer);

            newRobloxTitle = titleBuffer.TrimEnd('\0').ToString();

            if (newRobloxTitle != robloxTitle)
            {
                App.Logger.WriteLine(LOG_IDENT, $"Setting Roblox title back to {robloxTitle}");
                PInvoke.SetWindowText(_hWnd, robloxTitle);
            }
        }
    }
}
