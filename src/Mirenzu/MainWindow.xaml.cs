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
            _settingsView.Initialize(_workspace);
            _settingsView.SettingsApplied += (s2, e2) =>
            {
                _liveView.Grid.RefreshCarouselInterval();
                _playbackView.Grid.RefreshCarouselInterval();
            };

            _viewsList.ItemsSource = _workspace.ViewLayouts;
            _favoritesList.ItemsSource = _workspace.Favorites;
            _workspace.ViewLayouts.CollectionChanged += (s2, e2) => SyncViewsHint();
            SyncViewsHint();

            _workspace.Monitoring.Changed += UpdatePill;
            UpdatePill();

            _sidebarVersion.Text = "MIRENZU " + (Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "");

            await _workspace.ConnectSavedAsync();

            // startup view
            var startup = _workspace.ViewLayouts.FirstOrDefault(v => v.Name == _workspace.Settings.StartupViewName);
            if (startup != null)
                _liveView.LoadLayout(startup);
        }

        private void OnClosed(object sender, EventArgs e)
        {
            _liveView.Grid.SetActive(false);
            _playbackView.Grid.SetActive(false);
            _workspace.Shutdown();
        }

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
                _navSettings.IsChecked == true ? (UIElement)_settingsView :
                _liveView;
            if (next == _activeView)
                return;

            _liveView.Visibility = Visibility.Collapsed;
            _playbackView.Visibility = Visibility.Collapsed;
            _monitorView.Visibility = Visibility.Collapsed;
            _settingsView.Visibility = Visibility.Collapsed;
            next.Visibility = Visibility.Visible;
            _activeView = next;

            // bound decoder load: only the visible tab's grid streams
            _liveView.Grid.SetActive(next == _liveView);
            _playbackView.Grid.SetActive(next == _playbackView);
            if (next == _playbackView)
                _playbackView.OnShown();
        }

        private void SwitchTab(int index)
        {
            switch (index)
            {
                case 0: _navLive.IsChecked = true; break;
                case 1: _navPlayback.IsChecked = true; break;
                case 2: _navMonitor.IsChecked = true; break;
                case 3: _navSettings.IsChecked = true; break;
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

        #region Status pill

        private void UpdatePill()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                var m = _workspace.Monitoring;
                _pillText.Text = m.PillText;
                _pillDot.Fill = HealthBrushes.For(m.PillLevel);
            }));
        }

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
            entries.Add(new PaletteEntry { Icon = "⚙", Label = "Go to Settings", Badge = "4", Action = () => SwitchTab(3) });
            foreach (var n in new[] { 1, 2, 3, 4 })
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

            // cameras across all connected sites
            try
            {
                foreach (var cam in Configuration.Instance.GetItemsByKind(Kind.Camera, ItemHierarchy.SystemDefined))
                {
                    var c = cam;
                    entries.Add(new PaletteEntry
                    {
                        Icon = "◎",
                        Label = c.Name,
                        Detail = "camera",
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

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.K)
            {
                OpenPalette();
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
