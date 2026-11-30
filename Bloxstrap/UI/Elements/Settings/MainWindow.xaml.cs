using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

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

        private const double SelectionAnimationMilliseconds = 240;

        /// <summary>
        /// Slides a lightweight outline under the selected sidebar entry. Page
        /// content itself is deliberately not animated, so a new page is usable
        /// immediately and animated backgrounds do not make navigation feel stuck.
        /// </summary>
        private void MoveSelectionOutline()
        {
            if (!IsLoaded || RootNavigation.Current is null)
                return;

            var selectedItem = RootNavigation.Items.OfType<NavigationItem>()
                .FirstOrDefault(item => item.PageType == RootNavigation.Current.PageType);
            if (selectedItem is null)
                return;

            FrameworkElement? target = FindNavigationVisual(RootNavigation, selectedItem);
            if (target is null || target.ActualWidth <= 0 || target.ActualHeight <= 0)
                return;

            try
            {
                var point = target.TransformToVisual(NavigationSelectionCanvas).Transform(new Point(0, 0));
                double left = point.X + 3;
                double top = point.Y + 1;
                double width = Math.Max(0, target.ActualWidth - 6);
                double height = Math.Max(0, target.ActualHeight - 2);

                double fromLeft = Canvas.GetLeft(NavigationSelectionOutline);
                double fromTop = Canvas.GetTop(NavigationSelectionOutline);
                double fromWidth = NavigationSelectionOutline.ActualWidth > 0
                    ? NavigationSelectionOutline.ActualWidth
                    : NavigationSelectionOutline.Width;
                double fromHeight = NavigationSelectionOutline.ActualHeight > 0
                    ? NavigationSelectionOutline.ActualHeight
                    : NavigationSelectionOutline.Height;

                NavigationSelectionOutline.BeginAnimation(Canvas.LeftProperty, null);
                NavigationSelectionOutline.BeginAnimation(Canvas.TopProperty, null);
                NavigationSelectionOutline.BeginAnimation(FrameworkElement.WidthProperty, null);
                NavigationSelectionOutline.BeginAnimation(FrameworkElement.HeightProperty, null);
                Canvas.SetLeft(NavigationSelectionOutline, left);
                Canvas.SetTop(NavigationSelectionOutline, top);
                NavigationSelectionOutline.Width = width;
                NavigationSelectionOutline.Height = height;

                var ease = new System.Windows.Media.Animation.CubicEase
                {
                    EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut
                };
                var duration = TimeSpan.FromMilliseconds(SelectionAnimationMilliseconds);

                Animate(Canvas.LeftProperty, Canvas.GetLeft(NavigationSelectionOutline), left);
                Animate(Canvas.TopProperty, Canvas.GetTop(NavigationSelectionOutline), top);
                Animate(FrameworkElement.WidthProperty, NavigationSelectionOutline.Width, width);
                Animate(FrameworkElement.HeightProperty, NavigationSelectionOutline.Height, height);

                void Animate(DependencyProperty property, double from, double to)
                {
                    if (double.IsNaN(from)) from = to;
                    NavigationSelectionOutline.BeginAnimation(property,
                        new System.Windows.Media.Animation.DoubleAnimation(from, to, duration)
                        {
                            EasingFunction = ease,
                            FillBehavior = System.Windows.Media.Animation.FillBehavior.HoldEnd
                        });
                }
            }
            catch (InvalidOperationException)
            {
                // The control can be reparented while WPF is completing navigation.
                // The next navigation/layout pass will position the indicator.
            }
        }

        private static FrameworkElement? FindNavigationVisual(DependencyObject root, NavigationItem item)
        {
            if (ReferenceEquals(root, item))
                return root as FrameworkElement;

            if (root is FrameworkElement container && ReferenceEquals(container.DataContext, item))
                return container;

            if (root is not System.Windows.Media.Visual && root is not System.Windows.Media.Media3D.Visual3D)
                return null;

            int children = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int index = 0; index < children; index++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(root, index);
                var match = FindNavigationVisual(child, item);
                if (match is not null)
                    return match;
            }

            return null;
        }

        // we should cache this
        private List<SearchBarItem>? _searchIndex;

        public MainWindow(bool showAlreadyRunningWarning)
        {
            var viewModel = new MainWindowViewModel();

            viewModel.RequestSaveNoticeEvent += (_, _) => SettingsSavedSnackbar.Show();
            viewModel.RequestCloseWindowEvent += (_, _) => Close();

            DataContext = viewModel;

            InitializeComponent();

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
            Loaded += (_, _) => Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.Loaded, new Action(MoveSelectionOutline));

            void OnNavigation(object? sender, RoutedNavigationEventArgs e)
            {
                INavigationItem? currentPage = RootNavigation.Current;
                App.State.Prop.LastPage = currentPage?.PageType.FullName!;

                Dispatcher.BeginInvoke(
                    System.Windows.Threading.DispatcherPriority.Loaded, new Action(MoveSelectionOutline));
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

        #endregion INavigationWindow methods

        private void WpfUiWindow_Closing(object sender, CancelEventArgs e)
        {
            if (App.FastFlags.Changed || App.PendingSettingTasks.Any())
            {
                var result = Frontend.ShowMessageBox(Strings.Menu_UnsavedChanges, MessageBoxImage.Warning, MessageBoxButton.YesNo);

                if (result != MessageBoxResult.Yes)
                    e.Cancel = true;
            }

            _state.Width = this.Width;
            _state.Height = this.Height;

            _state.Top = this.Top;
            _state.Left = this.Left;

            App.State.Save();
        }

        private void WpfUiWindow_Closed(object sender, EventArgs e)
        {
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