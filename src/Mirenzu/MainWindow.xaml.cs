using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Mirenzu.Controls;
using Mirenzu.Models;
using Mirenzu.Services;
using Mirenzu.Windows;
using VideoOS.Platform;

namespace Mirenzu
{
    public partial class MainWindow : Window
    {
        private readonly Workspace _workspace = new Workspace();
        private UIElement _activeView;

        public System.Collections.ObjectModel.ObservableCollection<ViewModels.SiteNodeViewModel> Sites => _workspace.Sites;

        public MainWindow()
        {
            DataContext = this;
            InitializeComponent();
            _activeView = _liveView;
            Loaded += OnLoaded;
            Closed += OnClosed;
            SourceInitialized += (s, e) => EnableDarkTitleBar();
        }

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            _workspace.Initialize(Dispatcher);

            _liveView.Initialize(_workspace);
            _playbackView.Initialize(_workspace);
            _monitorView.Initialize(_workspace);
            _monitorView.CameraTweakRequested += id => { SwitchTab(3); _tweakView.FocusCamera(id); };
            _tweakView.Initialize(_workspace);
            _reportsView.Initialize(_workspace);
            _settingsView.Initialize(_workspace);
            _settingsView.SettingsApplied += (s2, e2) =>
            {
                _liveView.Grid.RefreshCarouselInterval();
                _playbackView.Grid.RefreshCarouselInterval();
            };

            // tile "open in playback" chip: jump tabs with the camera loaded 1x1
            _liveView.Grid.OpenInPlayback += camera =>
            {
                SwitchTab(1);
                _playbackView.Grid.FillWithCameras(new List<Item> { camera });
            };

            RestoreWindowPlacement();

            // grouped by folder (imported XProtect views keep their server-side group)
            var viewsView = new System.Windows.Data.ListCollectionView(_workspace.ViewLayouts);
            viewsView.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(ViewLayout.Group)));
            viewsView.SortDescriptions.Add(new System.ComponentModel.SortDescription(nameof(ViewLayout.Group), System.ComponentModel.ListSortDirection.Ascending));
            viewsView.SortDescriptions.Add(new System.ComponentModel.SortDescription(nameof(ViewLayout.Name), System.ComponentModel.ListSortDirection.Ascending));
            _viewsList.ItemsSource = viewsView;
            _favoritesList.ItemsSource = _workspace.Favorites;
            _workspace.ViewLayouts.CollectionChanged += (s2, e2) => SyncViewsHint();
            SyncViewsHint();

            _workspace.Monitoring.Changed += UpdatePill;
            _workspace.SiteConnected += n => UpdatePill();
            _sitesStatusList.ItemsSource = _workspace.Sites;
            _workspace.Sites.CollectionChanged += (s2, e2) => UpdatePill();
            UpdatePill();

            _tasksList.ItemsSource = _workspace.TaskCenter.Tasks;
            _workspace.TaskCenter.Changed += UpdateTasksChip;

            _sidebarVersion.Text = "MIRENZU " + (Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "");

            if (_workspace.Settings.LaunchFullscreen)
                EnterFullscreen();
            ApplyDiagnosticsOverlay();
            ApplyBranding();

            // role-based tab gating (docs/PERMISSIONS.md phase 1)
            _workspace.Permissions.Changed += () => Dispatcher.BeginInvoke(new Action(ApplyPermissionGating));

            await _workspace.ConnectSavedAsync();

            // startup view
            var startup = _workspace.ViewLayouts.FirstOrDefault(v =>
                v.DisplayPath == _workspace.Settings.StartupViewName || v.Name == _workspace.Settings.StartupViewName);
            if (startup != null)
                _liveView.LoadLayout(startup);

            // server-side (Smart Client) views the user can access
            _xpViewsTree.ItemsSource = _workspace.XpViewTree;
            _ = _workspace.LoadXProtectViewsAsync();

            // reopen last session's wall windows (the implicit workspace)
            foreach (var wallState in _workspace.Settings.Walls.ToList())
                OpenWallWindow(wallState);

            // configuration loads lazily; sweep again once things settle
            var settle = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            settle.Tick += (s2, e2) =>
            {
                settle.Stop();
                _workspace.RefreshCameraTree();
                _workspace.Monitoring.RefreshAllCaches();
                _ = _workspace.LoadXProtectViewsAsync(); // view groups often finish loading late
            };
            settle.Start();
        }

        /// <summary>Custom branding: replaces the wordmark and/or aperture logo in the top bar.</summary>
        public void ApplyBranding()
        {
            _wordmark.Text = string.IsNullOrWhiteSpace(_workspace.Settings.BrandTitle)
                ? "MIRENZU" : _workspace.Settings.BrandTitle;
            var logoPath = _workspace.Settings.BrandLogoPath;
            if (!string.IsNullOrWhiteSpace(logoPath) && System.IO.File.Exists(logoPath))
            {
                try
                {
                    var bmp = new System.Windows.Media.Imaging.BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                    bmp.UriSource = new Uri(logoPath);
                    bmp.EndInit();
                    _logoImage.Source = bmp;
                    _logoImage.Visibility = Visibility.Visible;
                    _logoCanvas.Visibility = Visibility.Collapsed;
                    return;
                }
                catch (Exception ex)
                {
                    App.Log("Brand logo load: " + ex.Message);
                }
            }
            _logoImage.Visibility = Visibility.Collapsed;
            _logoCanvas.Visibility = Visibility.Visible;
        }

        public void ApplyDiagnosticsOverlay()
        {
            try
            {
                EnvironmentManager.Instance.EnvironmentOptions["PlayerDiagnosticLevel"] =
                    _workspace.Settings.DiagnosticsOverlay ? "3" : "0";
                EnvironmentManager.Instance.FireEnvironmentOptionsChangedEvent();
            }
            catch (Exception ex)
            {
                App.Log("Diagnostics overlay: " + ex.Message);
            }
        }

        private void OnClosed(object sender, EventArgs e)
        {
            SaveWindowPlacement(); // captures wall states before they close
            foreach (var wall in _walls.ToList())
                wall.Close();
            _liveView.Grid.SetActive(false);
            _playbackView.Grid.SetActive(false);
            _workspace.Shutdown();
        }

        #region Wall windows

        private readonly List<Windows.WallWindow> _walls = new List<Windows.WallWindow>();

        public void OpenWallWindow(WallState state = null)
        {
            var wall = new Windows.WallWindow(_workspace);
            _walls.Add(wall);
            wall.WallClosed += (s, e) => _walls.Remove((Windows.WallWindow)s);
            if (state != null)
            {
                wall.RestoreState(state);
            }
            else
            {
                // default onto the next monitor when one exists
                try
                {
                    var screens = System.Windows.Forms.Screen.AllScreens;
                    if (screens.Length > 1)
                    {
                        var current = System.Windows.Forms.Screen.FromHandle(
                            new System.Windows.Interop.WindowInteropHelper(this).Handle);
                        var next = screens.FirstOrDefault(sc => sc.DeviceName != current.DeviceName) ?? screens[0];
                        wall.MoveToScreen(next);
                    }
                }
                catch (Exception ex)
                {
                    App.Log("Wall placement: " + ex.Message);
                }
            }
            wall.Show();
        }

        #endregion

        #region Window placement (first step toward multi-monitor workspaces)

        private void RestoreWindowPlacement()
        {
            var s = _workspace.Settings;
            if (s.WindowWidth > 200 && s.WindowHeight > 200 &&
                s.WindowLeft >= SystemParameters.VirtualScreenLeft - 50 &&
                s.WindowTop >= SystemParameters.VirtualScreenTop - 50 &&
                s.WindowLeft < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth &&
                s.WindowTop < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = s.WindowLeft;
                Top = s.WindowTop;
                Width = s.WindowWidth;
                Height = s.WindowHeight;
            }
            if (s.WindowMaximized && !_isFullscreen)
                WindowState = WindowState.Maximized;
        }

        private void SaveWindowPlacement()
        {
            var s = _workspace.Settings;
            var bounds = WindowState == WindowState.Normal
                ? new Rect(Left, Top, Width, Height)
                : RestoreBounds;
            if (bounds.Width > 0)
            {
                s.WindowLeft = bounds.Left;
                s.WindowTop = bounds.Top;
                s.WindowWidth = bounds.Width;
                s.WindowHeight = bounds.Height;
            }
            s.WindowMaximized = WindowState == WindowState.Maximized && !_isFullscreen;
            s.Walls = _walls.Select(w => w.CaptureState()).ToList();
            _workspace.SaveSettings();
        }

        #endregion

        private void SyncViewsHint()
        {
            _noViewsHint.Visibility = _workspace.ViewLayouts.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        #region Navigation

        private void NavChanged(object sender, RoutedEventArgs e)
        {
            if (_liveView == null || _workspace == null)
                return; // during InitializeComponent

            UIElement next =
                _navPlayback.IsChecked == true ? (UIElement)_playbackView :
                _navMonitor.IsChecked == true ? _monitorView :
                _navTweak.IsChecked == true ? (UIElement)_tweakView :
                _navReports.IsChecked == true ? (UIElement)_reportsView :
                _navSettings.IsChecked == true ? (UIElement)_settingsView :
                _liveView;
            if (next == _activeView)
                return;

            _liveView.Visibility = Visibility.Collapsed;
            _playbackView.Visibility = Visibility.Collapsed;
            _monitorView.Visibility = Visibility.Collapsed;
            _tweakView.Visibility = Visibility.Collapsed;
            _reportsView.Visibility = Visibility.Collapsed;
            _settingsView.Visibility = Visibility.Collapsed;
            next.Visibility = Visibility.Visible;
            _activeView = next;
            if (next == _tweakView)
                _tweakView.OnShown();
            else
                _tweakView.OnHidden(); // stop the config-editor preview stream
            if (next == _reportsView)
                _reportsView.OnShown();

            // bound decoder load: only the visible tab's grid streams
            _liveView.Grid.SetActive(next == _liveView);
            _playbackView.Grid.SetActive(next == _playbackView);
            if (next == _playbackView)
            {
                // continuity: an empty playback wall adopts whatever Live is showing
                if (_playbackView.Grid.CountAssignedTiles() == 0 && _liveView.Grid.CountAssignedTiles() > 0)
                    _playbackView.AdoptLayout(_liveView.Grid.CaptureLayout("~live~"));
                _playbackView.OnShown();
            }
            if (next == _monitorView)
                _workspace.Monitoring.RefreshAllCaches();
        }

        #region Sidebar collapse / fullscreen

        private bool _sidebarCollapsed;
        private bool _isFullscreen;
        private WindowState _priorState;
        private WindowStyle _priorStyle;

        private void SidebarToggleClicked(object sender, RoutedEventArgs e)
        {
            _sidebarCollapsed = !_sidebarCollapsed;
            _sidebar.Width = _sidebarCollapsed ? 56 : 228;
            var vis = _sidebarCollapsed ? Visibility.Collapsed : Visibility.Visible;
            _sections.Visibility = vis;
            _sidebarVersion.Visibility = vis;
            _lblLive.Visibility = vis;
            _lblPlayback.Visibility = vis;
            _lblMonitor.Visibility = vis;
            _lblTweak.Visibility = vis;
            _lblReports.Visibility = vis;
            _lblSettings.Visibility = vis;
            _sidebarToggle.Content = _sidebarCollapsed ? "" : ""; // » to expand, « to collapse
            _sidebarToggle.ToolTip = _sidebarCollapsed ? "Expand sidebar" : "Collapse sidebar";
        }

        public void ToggleFullscreen()
        {
            if (!_isFullscreen)
                EnterFullscreen();
            else
                ExitFullscreen();
        }

        private void EnterFullscreen()
        {
            if (_isFullscreen) return;
            _priorState = WindowState;
            _priorStyle = WindowStyle;
            _isFullscreen = true;
            WindowState = WindowState.Normal; // reset so Maximized recalculates over the taskbar
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
            SetChromeVisible(false); // video wall: nothing but the camera grid
        }

        private void ExitFullscreen()
        {
            if (!_isFullscreen) return;
            _isFullscreen = false;
            WindowStyle = _priorStyle;
            ResizeMode = ResizeMode.CanResize;
            WindowState = _priorState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
            SetChromeVisible(true);
        }

        private void SetChromeVisible(bool visible)
        {
            var vis = visible ? Visibility.Visible : Visibility.Collapsed;
            _topbar.Visibility = vis;
            _sidebar.Visibility = vis;
            _liveView.SetChromeVisible(visible);
            _playbackView.SetChromeVisible(visible);
        }

        #endregion

        /// <summary>Access-based enumeration: tabs the role cannot use disappear.
        /// A tab shows when ANY connected site grants the feature; the server still
        /// enforces every action regardless of what the UI shows.</summary>
        private void ApplyPermissionGating()
        {
            var permissions = _workspace.Permissions;
            bool playback = permissions.AnyPlayback;
            bool configApi = permissions.AnyConfigApi;
            _navPlayback.Visibility = playback ? Visibility.Visible : Visibility.Collapsed;
            _navTweak.Visibility = configApi ? Visibility.Visible : Visibility.Collapsed;
            _navReports.Visibility = configApi ? Visibility.Visible : Visibility.Collapsed;
            if ((!playback && _navPlayback.IsChecked == true) ||
                (!configApi && (_navTweak.IsChecked == true || _navReports.IsChecked == true)))
                SwitchTab(0);
        }

        private void SwitchTab(int index)
        {
            switch (index)
            {
                case 0: _navLive.IsChecked = true; break;
                case 1: _navPlayback.IsChecked = true; break;
                case 2: _navMonitor.IsChecked = true; break;
                case 3: _navTweak.IsChecked = true; break;
                case 4: _navReports.IsChecked = true; break;
                case 5: _navSettings.IsChecked = true; break;
            }
        }

        private CameraGridControl ActiveGrid =>
            _activeView == _playbackView ? _playbackView.Grid :
            _activeView == _liveView ? _liveView.Grid : null;

        #endregion

        #region Sidebar interactions

        private void ViewClicked(object sender, MouseButtonEventArgs e)
        {
            if (!(_viewsList.SelectedItem is ViewLayout layout))
                return;
            if (_activeView == _playbackView)
                _playbackView.LoadLayout(layout);
            else
            {
                if (_activeView != _liveView)
                    SwitchTab(0);
                _liveView.LoadLayout(layout);
            }
            _viewsList.SelectedItem = null;
        }

        private Point _dragOrigin;

        private void DragOriginDown(object sender, MouseButtonEventArgs e)
        {
            _dragOrigin = e.GetPosition(this);
        }

        private bool PassedDragThreshold(MouseEventArgs e)
        {
            var pos = e.GetPosition(this);
            return Math.Abs(pos.X - _dragOrigin.X) > SystemParameters.MinimumHorizontalDragDistance ||
                   Math.Abs(pos.Y - _dragOrigin.Y) > SystemParameters.MinimumVerticalDragDistance;
        }

        private void SiteTreeMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || !PassedDragThreshold(e))
                return;
            if ((e.OriginalSource as FrameworkElement)?.DataContext is ViewModels.CameraNodeViewModel cam && cam.Item != null)
                DragDrop.DoDragDrop(_siteTree, new DataObject("MirenzuCamera", cam.Item), DragDropEffects.Copy);
        }

        private void FavoritesMouseMove(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || !PassedDragThreshold(e))
                return;
            if ((e.OriginalSource as FrameworkElement)?.DataContext is CameraRef reference)
            {
                var item = _workspace.ResolveCamera(reference);
                if (item != null)
                    DragDrop.DoDragDrop(_favoritesList, new DataObject("MirenzuCamera", item), DragDropEffects.Copy);
            }
        }

        private void SiteTreeDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (_siteTree.SelectedItem is ViewModels.CameraNodeViewModel camera && camera.Item != null)
            {
                var grid = ActiveGrid;
                if (grid == null) { SwitchTab(0); grid = _liveView.Grid; }
                grid.AssignToSelected(camera.Item);
                e.Handled = true;
            }
            else if (_siteTree.SelectedItem is ViewModels.GroupNodeViewModel group)
            {
                var cameras = group.CollectCameras();
                if (cameras.Count > 0)
                {
                    var grid = ActiveGrid;
                    if (grid == null) { SwitchTab(0); grid = _liveView.Grid; }
                    grid.FillWithCameras(cameras);
                    e.Handled = true;
                }
            }
        }

        /// <summary>Lightweight feedback via the Task Center chip (no toast infrastructure).</summary>
        private void ShowToast(string message)
        {
            _workspace.TaskCenter.Start("My Views", message).Complete(message);
        }

        /// <summary>Copies the selected XProtect view (or group) into local My Views,
        /// so it persists per Windows account and loads on wall windows.</summary>
        private void XpViewSaveLocalClicked(object sender, RoutedEventArgs e)
        {
            if (_xpViewsTree.SelectedItem is ViewModels.XpViewViewModel view)
            {
                var layout = _workspace.ImportXpView(view);
                ShowToast(layout != null
                    ? $"Saved '{layout.Name}' to My Views"
                    : $"'{view.Name}': no accessible cameras resolved");
            }
            else if (_xpViewsTree.SelectedItem is ViewModels.XpViewGroupViewModel group)
            {
                int imported = _workspace.ImportXpGroup(group);
                ShowToast(imported > 0
                    ? $"Saved {imported} view(s) from '{group.Name}' to My Views"
                    : $"'{group.Name}': no views could be imported");
            }
        }

        /// <summary>Expanding the sidebar section re-syncs the server-side views on demand
        /// (federated view groups often aren't ready during the startup sweeps);
        /// the sync's progress shows in the tasks chip, re-triggers no-op while one runs.</summary>
        private void XpViewsExpanded(object sender, RoutedEventArgs e)
        {
            if (_workspace != null)
                _ = _workspace.LoadXProtectViewsAsync();
        }

        private void XpViewsDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (_xpViewsTree.SelectedItem is ViewModels.XpViewViewModel view)
            {
                var cameras = _workspace.ResolveXpViewCameras(view);
                if (cameras.Count > 0)
                {
                    var grid = ActiveGrid;
                    if (grid == null) { SwitchTab(0); grid = _liveView.Grid; }
                    grid.FillWithCameras(cameras);
                }
                else
                {
                    App.Log($"XProtect view '{view.Name}': no accessible cameras resolved");
                }
                e.Handled = true;
            }
        }

        #region My Views context menu

        private void ViewsListRightClick(object sender, MouseButtonEventArgs e)
        {
            // right-click selects the row under the cursor so the menu targets it
            if (System.Windows.Controls.ItemsControl.ContainerFromElement(_viewsList, e.OriginalSource as DependencyObject)
                is System.Windows.Controls.ListBoxItem item)
                item.IsSelected = true;
        }

        private void ViewsMenuOpening(object sender, System.Windows.Controls.ContextMenuEventArgs e)
        {
            if (!(_viewsList.SelectedItem is ViewLayout layout))
            {
                e.Handled = true; // no row under the cursor - nothing to act on
                return;
            }
            bool grouped = !string.IsNullOrEmpty(layout.Group);
            _viewMenuDeleteGroup.Visibility = grouped ? Visibility.Visible : Visibility.Collapsed;
            _viewMenuDeleteGroup.Header = grouped ? $"Delete group '{layout.Group}'" : "Delete group";
        }

        private void ViewRenameClicked(object sender, RoutedEventArgs e)
        {
            if (!(_viewsList.SelectedItem is ViewLayout layout))
                return;
            var dialog = new Mirenzu.Windows.TextPromptWindow("Rename view",
                "New name:", layout.Name) { Owner = this };
            if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.Value))
                _workspace.RenameLayout(layout, dialog.Value);
        }

        private void ViewMoveGroupClicked(object sender, RoutedEventArgs e)
        {
            if (!(_viewsList.SelectedItem is ViewLayout layout))
                return;
            var dialog = new Mirenzu.Windows.TextPromptWindow("Move to group",
                "Group name (new name creates the group, blank ungroups):", layout.Group ?? "") { Owner = this };
            if (dialog.ShowDialog() == true)
                _workspace.MoveLayoutToGroup(layout, dialog.Value);
        }

        private void ViewDeleteClicked(object sender, RoutedEventArgs e)
        {
            if (!(_viewsList.SelectedItem is ViewLayout layout))
                return;
            if (MessageBox.Show(this, $"Delete view '{layout.DisplayPath}'?", "Delete view",
                    MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                _workspace.DeleteLayout(layout);
        }

        private void ViewDeleteGroupClicked(object sender, RoutedEventArgs e)
        {
            if (!(_viewsList.SelectedItem is ViewLayout layout) || string.IsNullOrEmpty(layout.Group))
                return;
            DeleteGroupWithConfirm(layout.Group);
        }

        private void DeleteGroupWithConfirm(string group)
        {
            int count = _workspace.ViewLayouts.Count(v =>
                string.Equals(v.Group, group, StringComparison.OrdinalIgnoreCase));
            if (MessageBox.Show(this, $"Delete group '{group}' and its {count} view(s)?",
                    "Delete group", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                _workspace.DeleteLayoutGroup(group);
        }

        /// <summary>Bulk deletes on the VIEWS header are an admin affordance
        /// (same Config API gate as Tweak/Administration).</summary>
        private void ViewsHeaderMenuOpening(object sender, System.Windows.Controls.ContextMenuEventArgs e)
        {
            if (!_workspace.Permissions.AnyConfigApi || _workspace.ViewLayouts.Count == 0)
            {
                e.Handled = true;
                return;
            }
            _viewsMenuDeleteAll.Header = $"Delete all {_workspace.ViewLayouts.Count} view(s)...";
        }

        private void ViewsDeleteAllClicked(object sender, RoutedEventArgs e)
        {
            int count = _workspace.ViewLayouts.Count;
            if (count == 0)
                return;
            if (MessageBox.Show(this,
                    $"Delete ALL {count} saved view(s), including every group? This cannot be undone.",
                    "Delete all views", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
                _workspace.DeleteAllLayouts();
        }

        /// <summary>The group headers' DataContext is the ListCollectionView group;
        /// its Name is the group string.</summary>
        private static string GroupNameFromHeader(object element) =>
            ((element as FrameworkElement)?.DataContext as System.Windows.Data.CollectionViewGroup)?.Name as string;

        private void GroupHeaderMenuOpening(object sender, System.Windows.Controls.ContextMenuEventArgs e)
        {
            if (string.IsNullOrEmpty(GroupNameFromHeader(sender)) || !_workspace.Permissions.AnyConfigApi)
                e.Handled = true;
        }

        private void GroupHeaderDeleteClicked(object sender, RoutedEventArgs e)
        {
            var target = ((sender as System.Windows.Controls.MenuItem)?.Parent
                as System.Windows.Controls.ContextMenu)?.PlacementTarget;
            var group = GroupNameFromHeader(target);
            if (!string.IsNullOrEmpty(group))
                DeleteGroupWithConfirm(group);
        }

        #endregion

        private void FavoriteClicked(object sender, MouseButtonEventArgs e)
        {
            if (!(_favoritesList.SelectedItem is CameraRef reference))
                return;
            var item = _workspace.ResolveCamera(reference);
            var grid = ActiveGrid ?? _liveView.Grid;
            if (item != null)
            {
                if (_activeView != _liveView && _activeView != _playbackView)
                    SwitchTab(0);
                grid.AssignToSelected(item);
            }
            _favoritesList.SelectedItem = null;
        }

        #endregion

        #region Tasks chip

        private void UpdateTasksChip()
        {
            int running = _workspace.TaskCenter.RunningCount;
            if (running > 0)
            {
                _tasksChip.Visibility = Visibility.Visible;
                _tasksChipText.Text = running == 1 ? "1 task" : running + " tasks";
            }
            else if (_workspace.TaskCenter.Tasks.Count > 0)
            {
                // keep the chip so finished work can still be reviewed, but calm it down
                _tasksChip.Visibility = Visibility.Visible;
                _tasksChipText.Text = "tasks";
            }
            else
            {
                _tasksChip.Visibility = Visibility.Collapsed;
            }
        }

        private void TasksChipClicked(object sender, MouseButtonEventArgs e)
        {
            _tasksPopup.IsOpen = !_tasksPopup.IsOpen;
        }

        #endregion

        #region Status pill

        private void UpdatePill()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                // login failures outrank monitoring state: they need the user to act
                int failed = _workspace.Sites.Count(s => s.Status == ViewModels.SiteStatus.Failed);
                if (failed > 0)
                {
                    _pillText.Text = $"{failed} site(s) failed to connect - click to fix";
                    _pillDot.Fill = HealthBrushes.Down;
                    return;
                }
                var m = _workspace.Monitoring;
                _pillText.Text = m.PillText;
                _pillDot.Fill = HealthBrushes.For(m.PillLevel);
            }));
        }

        #region Site status popup (pill)

        private void PillClicked(object sender, MouseButtonEventArgs e)
        {
            _sitesPopupEmpty.Visibility = _workspace.Sites.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            _sitesPopup.IsOpen = !_sitesPopup.IsOpen;
        }

        private async void SiteRetryClicked(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.Tag is ViewModels.SiteNodeViewModel node))
                return;
            _sitesPopup.IsOpen = false;
            await _workspace.ReconnectSiteAsync(node);
        }

        private async void SiteEditClicked(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.Tag is ViewModels.SiteNodeViewModel node) || node.Profile == null)
                return;
            _sitesPopup.IsOpen = false;
            var dialog = new Mirenzu.Windows.SiteAddWindow(_workspace.Connections, node.Profile) { Owner = this };
            if (dialog.ShowDialog() == true)
                await _workspace.ReplaceSiteAsync(node, dialog.Profile);
        }

        private void SiteRemoveClicked(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.Tag is ViewModels.SiteNodeViewModel node))
                return;
            _sitesPopup.IsOpen = false;
            if (MessageBox.Show(this, $"Remove site '{node.Name}' from MIRENZU?", "Remove site",
                    MessageBoxButton.YesNo) != MessageBoxResult.Yes)
                return;
            try
            {
                _workspace.RemoveSite(node);
            }
            catch (Exception ex)
            {
                App.Log("Remove site: " + ex);
                MessageBox.Show(this, "Remove failed: " + ex.Message, "Remove site");
            }
        }

        #endregion

        #endregion

        #region Command palette & shortcuts

        private void SearchClicked(object sender, MouseButtonEventArgs e) => OpenPalette();

        private void OpenPalette()
        {
            var entries = new List<PaletteEntry>();

            // commands
            entries.Add(new PaletteEntry { Icon = "▦", Label = "Go to Live", Badge = "1", Action = () => SwitchTab(0) });
            entries.Add(new PaletteEntry { Icon = "⏱", Label = "Go to Playback", Badge = "2", Action = () => SwitchTab(1) });
            entries.Add(new PaletteEntry { Icon = "♡", Label = "Go to Monitor", Badge = "3", Action = () => SwitchTab(2) });
            entries.Add(new PaletteEntry { Icon = "🔧", Label = "Go to Tweak", Badge = "4", Action = () => SwitchTab(3) });
            entries.Add(new PaletteEntry { Icon = "▤", Label = "Go to Reports", Badge = "5", Action = () => SwitchTab(4) });
            entries.Add(new PaletteEntry { Icon = "⚙", Label = "Go to Settings", Badge = "6", Action = () => SwitchTab(5) });
            entries.Add(new PaletteEntry { Icon = "⛶", Label = "Toggle fullscreen", Badge = "F11", Action = ToggleFullscreen });
            foreach (var n in new[] { 1, 2, 3, 4, 5, 6 })
                entries.Add(new PaletteEntry
                {
                    Icon = "▦",
                    Label = $"Grid {n}×{n}",
                    Detail = "layout",
                    Action = () => ActiveGrid?.SetGrid(n, n)
                });

            // saved views
            foreach (var layout in _workspace.ViewLayouts)
            {
                var l = layout;
                entries.Add(new PaletteEntry
                {
                    Icon = "❐",
                    Label = l.Name,
                    Detail = $"view · {l.Rows}×{l.Cols}",
                    Action = () =>
                    {
                        if (_activeView == _playbackView) _playbackView.LoadLayout(l);
                        else { SwitchTab(0); _liveView.LoadLayout(l); }
                    }
                });
            }

            // device groups: selecting one fills the wall with the group's cameras
            foreach (var site in _workspace.Sites)
                AddGroupPaletteEntries(entries, site.TreeItems, site.Name);

            // server-side XProtect views the user can access
            AddXpViewPaletteEntries(entries, _workspace.XpViewTree);

            // every camera across all connected sites (the folder roots must be
            // recursed to reach real cameras), labeled with its site for context
            try
            {
                var roots = Configuration.Instance.GetItemsByKind(Kind.Camera, ItemHierarchy.SystemDefined);
                foreach (var cam in ItemTree.FlattenLeaves(roots, Kind.Camera))
                {
                    var c = cam;
                    entries.Add(new PaletteEntry
                    {
                        Icon = "◎",
                        Label = c.Name,
                        Detail = "camera · " + FindSiteNameFor(c),
                        Action = () =>
                        {
                            var grid = ActiveGrid;
                            if (grid == null) { SwitchTab(0); grid = _liveView.Grid; }
                            grid.AssignToSelected(c);
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                App.Log("Palette camera list: " + ex.Message);
            }

            new CommandPaletteWindow(entries) { Owner = this }.ShowDialog();
        }

        private void AddGroupPaletteEntries(List<PaletteEntry> entries, System.Collections.IEnumerable treeItems, string siteName)
        {
            foreach (var item in treeItems)
            {
                if (item is ViewModels.GroupNodeViewModel group)
                {
                    var g = group;
                    entries.Add(new PaletteEntry
                    {
                        Icon = "▣",
                        Label = g.Name,
                        Detail = "group · " + siteName,
                        Action = () =>
                        {
                            var cameras = g.CollectCameras();
                            if (cameras.Count == 0) return;
                            var grid = ActiveGrid;
                            if (grid == null) { SwitchTab(0); grid = _liveView.Grid; }
                            grid.FillWithCameras(cameras);
                        }
                    });
                    AddGroupPaletteEntries(entries, g.Items, siteName); // nested groups
                }
                else if (item is ViewModels.SiteNodeViewModel child)
                {
                    AddGroupPaletteEntries(entries, child.TreeItems, child.Name);
                }
            }
        }

        private void AddXpViewPaletteEntries(List<PaletteEntry> entries, System.Collections.IEnumerable nodes)
        {
            foreach (var node in nodes)
            {
                if (node is ViewModels.XpViewViewModel view)
                {
                    var v = view;
                    entries.Add(new PaletteEntry
                    {
                        Icon = "◫",
                        Label = v.Name,
                        Detail = "XProtect view · " + v.SiteName,
                        Action = () =>
                        {
                            var cameras = _workspace.ResolveXpViewCameras(v);
                            if (cameras.Count == 0) return;
                            var grid = ActiveGrid;
                            if (grid == null) { SwitchTab(0); grid = _liveView.Grid; }
                            grid.FillWithCameras(cameras);
                        }
                    });
                }
                else if (node is ViewModels.XpViewGroupViewModel group)
                {
                    AddXpViewPaletteEntries(entries, group.Items);
                }
            }
        }

        private string FindSiteNameFor(Item camera)
        {
            foreach (var site in _workspace.Sites)
            {
                var found = FindSiteName(site, camera.FQID.ServerId.Id);
                if (found != null)
                    return found;
            }
            return "unknown site";
        }

        private static string FindSiteName(ViewModels.SiteNodeViewModel node, Guid serverId)
        {
            if (node.Item != null && node.Item.FQID.ServerId.Id == serverId)
                return node.Name;
            foreach (var child in node.Children)
            {
                var found = FindSiteName(child, serverId);
                if (found != null)
                    return found;
            }
            return null;
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F11)
            {
                ToggleFullscreen();
                e.Handled = true;
                return;
            }
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.K)
            {
                OpenPalette();
                e.Handled = true;
                return;
            }
            // Ctrl+T / Ctrl+B: peek the top bar / sidebar (handy inside fullscreen video-wall)
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.T)
            {
                _topbar.Visibility = _topbar.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
                e.Handled = true;
                return;
            }
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.B)
            {
                _sidebar.Visibility = _sidebar.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
                e.Handled = true;
                return;
            }
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.S && _activeView == _liveView)
            {
                var dialog = new TextPromptWindow("Save view", "View name:") { Owner = this };
                if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.Value))
                    _workspace.SaveLayout(_liveView.Grid.CaptureLayout(dialog.Value.Trim()));
                e.Handled = true;
                return;
            }

            // remaining shortcuts only when not typing in a text field
            if (e.OriginalSource is System.Windows.Controls.TextBox ||
                e.OriginalSource is System.Windows.Controls.PasswordBox)
                return;

            var grid = ActiveGrid;
            switch (e.Key)
            {
                case Key.D1: SwitchTab(0); e.Handled = true; break;
                case Key.D2: SwitchTab(1); e.Handled = true; break;
                case Key.D3: SwitchTab(2); e.Handled = true; break;
                case Key.D4: SwitchTab(3); e.Handled = true; break;
                case Key.D5: SwitchTab(4); e.Handled = true; break;
                case Key.D6: SwitchTab(5); e.Handled = true; break;
                case Key.F:
                    if (grid?.SelectedTile != null && !grid.SelectedTile.IsEmpty)
                    {
                        grid.ToggleMaximize(grid.SelectedTile);
                        e.Handled = true;
                    }
                    break;
                case Key.Escape:
                    if (grid != null && grid.IsMaximized)
                    {
                        grid.RestoreFromMaximize();
                        e.Handled = true;
                    }
                    else if (_isFullscreen)
                    {
                        ExitFullscreen();
                        e.Handled = true;
                    }
                    break;
                case Key.Up: grid?.MoveSelection(-1, 0); e.Handled = grid != null; break;
                case Key.Down: grid?.MoveSelection(1, 0); e.Handled = grid != null; break;
                case Key.Left: grid?.MoveSelection(0, -1); e.Handled = grid != null; break;
                case Key.Right: grid?.MoveSelection(0, 1); e.Handled = grid != null; break;
                case Key.Space:
                    if (_activeView == _playbackView)
                    {
                        _workspace.Playback.PlayForward();
                        e.Handled = true;
                    }
                    break;
            }
        }

        #endregion

        #region Dark title bar

        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private void EnableDarkTitleBar()
        {
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                int enabled = 1;
                // DWMWA_USE_IMMERSIVE_DARK_MODE (20; 19 on older Win10 builds)
                if (DwmSetWindowAttribute(hwnd, 20, ref enabled, sizeof(int)) != 0)
                    DwmSetWindowAttribute(hwnd, 19, ref enabled, sizeof(int));
            }
            catch
            {
                // cosmetic only
            }
        }

        #endregion
    }
}
