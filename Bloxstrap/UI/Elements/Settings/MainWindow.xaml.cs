using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Bloxstrap.Utility;

using Wpf.Ui.Controls.Interfaces;
using Wpf.Ui.Mvvm.Contracts;
using Wpf.Ui.Common;
using Wpf.Ui.Controls;

using Bloxstrap.UI.ViewModels.Settings;
using Bloxstrap.UI.Elements.Settings.Pages;
using Bloxstrap.UI.Elements.Controls;

namespace Bloxstrap.UI.Elements.Settings
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : INavigationWindow
    {
        private Models.Persistable.WindowState _state => App.State.Prop.SettingsWindow;

        // we should cache this
        private List<SearchBarItem>? _searchIndex;
        private DateTime _debugGestureExpiresAt;
        public bool ReturnToMainMenuRequested { get; private set; }

        public MainWindow(bool showAlreadyRunningWarning)
        {
            var viewModel = new MainWindowViewModel();

            viewModel.RequestSaveNoticeEvent += (_, _) => SettingsSavedSnackbar.Show();
            viewModel.RequestCloseWindowEvent += (_, _) => Close();

            DataContext = viewModel;

            InitializeComponent();
            EnableNativeResizeHitTesting = true;

            PreviewKeyDown += DebugPreviewKeyDown;
            PreviewKeyUp += DebugPreviewKeyUp;
            PreviewMouseDown += DebugPreviewMouseDown;
            PreviewMouseUp += DebugPreviewMouseUp;
            AddHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(DebugFocusChanged), true);
            TextCompositionManager.AddPreviewTextInputHandler(this, DebugTextInput);

            App.Logger.WriteLine("MainWindow", "Initializing settings window");

            if (showAlreadyRunningWarning)
                ShowAlreadyRunningSnackbar();

            gbs.Opacity = viewModel.GBSEnabled ? 1 : 0.5;
            gbs.IsEnabled = viewModel.GBSEnabled; // binding doesnt work as expected so we are setting it in here instead

            LoadState();

            string? lastPageName = App.State.Prop.LastPage;
            Type? lastPage = lastPageName is null ? null : Type.GetType(lastPageName);

            App.RemoteData.Subscribe((object? sender, EventArgs e) => {
                RemoteDataBase Data = App.RemoteData.Prop;

                AlertBar.Visibility = Data.AlertEnabled ? Visibility.Visible : Visibility.Collapsed;
                AlertBar.Message = Data.AlertContent;
                AlertBar.Severity = Data.AlertSeverity;

                if (Data.KillFlags)
                    fastflags.PageType = typeof(FastFlagsDisabled);
            });

            if (lastPage != null)
                SafeNavigate(lastPage);

            RootNavigation.Navigated += OnNavigation!;

            void OnNavigation(object? sender, RoutedNavigationEventArgs e)
            {
                INavigationItem? currentPage = RootNavigation.Current;
                App.State.Prop.LastPage = currentPage?.PageType.FullName!;
                App.Logger.WriteLine("SettingsNavigation", currentPage?.PageType.FullName ?? "<unknown>");

                if (currentPage?.PageType == typeof(GlobalSettingsPage))
                    TryStartDebugMode();
                else if (_debugGestureExpiresAt != DateTime.MinValue)
                {
                    _debugGestureExpiresAt = DateTime.MinValue;
                }
            }

            // run scraper
            this.Loaded += (s, e) =>
            {
                Dispatcher.InvokeAsync(() =>
                {
                    BuildSearchIndexAutomatically();
                }, System.Windows.Threading.DispatcherPriority.Background);
            };
        }

        private void TryStartDebugMode()
        {
            if (!App.IsPreReleaseBuild || DateTime.UtcNow > _debugGestureExpiresAt)
                return;

            _debugGestureExpiresAt = DateTime.MinValue;
            App.Logger.WriteLine("DebugMode", "Global Settings opened after Alt+D.");
            if (!DebugConsole.Start())
                App.Logger.WriteLine("DebugMode", "Could not allocate the debug console.");
        }

        private void DebugPreviewKeyDown(object sender, KeyEventArgs e)
        {
            bool isDKey = e.Key == Key.D || (e.Key == Key.System && e.SystemKey == Key.D);
            if (App.IsPreReleaseBuild && isDKey && (Keyboard.Modifiers & ModifierKeys.Alt) != 0)
            {
                _debugGestureExpiresAt = DateTime.UtcNow.AddSeconds(10);
                App.Logger.WriteLine("DebugMode", "Alt+D gesture armed for Global Settings for 10 seconds.");
            }

            DebugConsole.WriteLine($"[UI] KeyDown key={e.Key}, modifiers={Keyboard.Modifiers}");
        }

        private void DebugPreviewKeyUp(object sender, KeyEventArgs e) =>
            DebugConsole.WriteLine($"[UI] KeyUp key={e.Key}, modifiers={Keyboard.Modifiers}");

        private void DebugPreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (gbs.IsMouseOver)
                TryStartDebugMode();

            DebugConsole.WriteLine($"[UI] MouseDown button={e.ChangedButton}, source={DescribeSource(e.OriginalSource)}");
        }

        private void DebugPreviewMouseUp(object sender, MouseButtonEventArgs e) =>
            DebugConsole.WriteLine($"[UI] MouseUp button={e.ChangedButton}, source={DescribeSource(e.OriginalSource)}");

        private void DebugFocusChanged(object sender, KeyboardFocusChangedEventArgs e) =>
            DebugConsole.WriteLine($"[UI] Focus source={DescribeSource(e.NewFocus)}");

        private void DebugTextInput(object sender, TextCompositionEventArgs e) =>
            DebugConsole.WriteLine($"[UI] TextInput received (length={e.Text.Length}; content omitted)");

        private static string DescribeSource(object? source)
        {
            if (source is FrameworkElement element)
                return $"{element.GetType().Name} name={element.Name}";

            return source?.GetType().Name ?? "<unknown>";
        }

        public void LoadState()
        {
            if (_state.Left > SystemParameters.VirtualScreenWidth)
                _state.Left = 0;

            if (_state.Top > SystemParameters.VirtualScreenHeight)
                _state.Top = 0;

            if (_state.Width > 0)
                this.Width = _state.Width;

            if (_state.Height > 0)
                this.Height = _state.Height;

            if (_state.Left > 0 && _state.Top > 0)
            {
                this.WindowStartupLocation = WindowStartupLocation.Manual;
                this.Left = _state.Left;
                this.Top = _state.Top;
            }
        }

        private async void SafeNavigate(Type page)
        {
            await Task.Delay(500); // same as below

            if (page == typeof(GlobalSettingsPage) && !App.GlobalSettings.Loaded)
                return; // prevent from navigating onto disabled page

            Navigate(page);
        }

        private async void ShowAlreadyRunningSnackbar()
        {
            await Task.Delay(500); // wait for everything to finish loading
            AlreadyRunningSnackbar.Show();
        }

        #region INavigationWindow methods

        public Frame GetFrame() => RootFrame;

        public INavigation GetNavigation() => RootNavigation;

        public bool Navigate(Type pageType) => RootNavigation.Navigate(pageType);

        public void SetPageService(IPageService pageService) => RootNavigation.PageService = pageService;

        public void ShowWindow() => Show();

        public void CloseWindow() => Close();

        public void ReturnToMainMenu()
        {
            ReturnToMainMenuRequested = true;
            Close();
        }

        #endregion INavigationWindow methods

        private void WpfUiWindow_Closing(object sender, CancelEventArgs e)
        {
            if (App.FastFlags.Changed || App.PendingSettingTasks.Any())
            {
                var result = Frontend.ShowMessageBox(Strings.Menu_UnsavedChanges, MessageBoxImage.Warning, MessageBoxButton.YesNo);

                if (result != MessageBoxResult.Yes)
                    e.Cancel = true;
            }

            if (e.Cancel)
            {
                ReturnToMainMenuRequested = false;
                return;
            }

            _state.Width = this.Width;
            _state.Height = this.Height;

            _state.Top = this.Top;
            _state.Left = this.Left;

            App.State.Save();
        }

        private void WpfUiWindow_Closed(object sender, EventArgs e)
        {
            if (ReturnToMainMenuRequested)
                return;

            if (App.LaunchSettings.TestModeFlag.Active)
                LaunchHandler.LaunchRoblox(LaunchMode.Player);
            else
                App.SoftTerminate();
        }

        private void BuildSearchIndexAutomatically()
        {
            _searchIndex = new List<SearchBarItem>();

            var navItems = RootNavigation.Items.OfType<NavigationItem>();

            foreach (var item in navItems)
            {
                if (item.PageType == null)
                    continue;

                if (Activator.CreateInstance(item.PageType) is Page pageInstance)
                {
                    var optionControls = FindLogicalChildren<OptionControl>(pageInstance);

                    foreach (var optionControl in optionControls)
                    {
                        if (optionControl.Header is string headerText && !string.IsNullOrWhiteSpace(headerText))
                        {
                            _searchIndex.Add(new SearchBarItem
                            {
                                DisplayName = headerText,
                                PageType = item.PageType
                            });
                        }
                    }
                }
            }
        }

        private static IEnumerable<T> FindLogicalChildren<T>(DependencyObject depObj) where T : DependencyObject
        {
            if (depObj == null)
                yield break;

            foreach (object rawChild in LogicalTreeHelper.GetChildren(depObj))
            {
                if (rawChild is DependencyObject child)
                {
                    if (child is T t)
                    {
                        yield return t;
                    }

                    foreach (T childOfChild in FindLogicalChildren<T>(child))
                    {
                        yield return childOfChild;
                    }
                }
            }
        }

        // should move to viewmodels but uhhh im kinda lazy
        private void AutoSuggestBoxTextChanged(object sender, TextChangedEventArgs e)
        {
            if (sender is AutoSuggestBox autoSuggestBox)
            {
                var currentText = autoSuggestBox.Text;

                if (string.IsNullOrWhiteSpace(currentText))
                {
                    autoSuggestBox.ItemsSource = null;
                    return;
                }

                var selectedSetting = _searchIndex?.FirstOrDefault(x => x.DisplayName.Equals(currentText, StringComparison.OrdinalIgnoreCase));

                if (selectedSetting is not null)
                {
                    Navigate(selectedSetting.PageType);
                    return;
                }

                var query = currentText.ToLower();
                autoSuggestBox.ItemsSource = _searchIndex?
                    .Where(x => x.DisplayName.ToLower().Contains(query))
                    .Select(x => x.DisplayName)
                    .ToList();
            }
        }
    }
}