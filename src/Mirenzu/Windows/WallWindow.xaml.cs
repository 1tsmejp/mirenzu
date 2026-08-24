using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Mirenzu.Models;
using Mirenzu.Services;

namespace Mirenzu.Windows
{
    /// <summary>
    /// A secondary live wall for another monitor: its own camera grid (always
    /// active, independent of the main window's tabs), a minimal toolbar, and
    /// F11 fullscreen. Placement + loaded view persist as part of the workspace.
    /// </summary>
    public partial class WallWindow : Window
    {
        private readonly Workspace _workspace;
        private bool _fullscreen;
        private WindowState _priorState;
        private string _currentViewName;
        private string _currentXpViewPath;
        private string _pendingXpViewPath;
        private bool _suppressCombo;

        public event EventHandler WallClosed;

        public WallWindow(Workspace workspace)
        {
            _workspace = workspace;
            InitializeComponent();
            _grid.Initialize(workspace, null); // live wall
            _grid.SetGrid(2, 2);
            _viewCombo.ItemsSource = workspace.ViewLayouts;
            RefreshXpViewCombo();
            // XProtect views load asynchronously after the sites connect - refill then
            _workspace.XpViewTree.CollectionChanged += XpTreeChanged;
            Closed += (s, e) =>
            {
                _workspace.XpViewTree.CollectionChanged -= XpTreeChanged;
                _grid.SetActive(false);
                WallClosed?.Invoke(this, EventArgs.Empty);
            };
            SourceInitialized += (s, e) => DarkTitleBar();
        }

        public WallState CaptureState()
        {
            var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            return new WallState
            {
                Left = bounds.Left,
                Top = bounds.Top,
                Width = bounds.Width,
                Height = bounds.Height,
                Fullscreen = _fullscreen,
                ViewName = _currentViewName,
                XpViewPath = _currentXpViewPath
            };
        }

        public void RestoreState(WallState state)
        {
            if (state.Width > 200 && state.Height > 200)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = state.Left;
                Top = state.Top;
                Width = state.Width;
                Height = state.Height;
            }
            if (!string.IsNullOrEmpty(state.ViewName))
            {
                var layout = _workspace.ViewLayouts.FirstOrDefault(v => v.DisplayPath == state.ViewName)
                          ?? _workspace.ViewLayouts.FirstOrDefault(v => v.Name == state.ViewName);
                if (layout != null)
                    LoadLayout(layout);
            }
            else if (!string.IsNullOrEmpty(state.XpViewPath))
            {
                _pendingXpViewPath = state.XpViewPath; // applied once the XP tree loads
                TryApplyPendingXpView();
            }
            if (state.Fullscreen)
                Loaded += (s, e) => EnterFullscreen();
        }

        #region XProtect views on this wall

        private void XpTreeChanged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                RefreshXpViewCombo();
                TryApplyPendingXpView();
            }));
        }

        private void RefreshXpViewCombo()
        {
            var selected = (_xpViewCombo.SelectedItem as XpComboEntry)?.Path;
            var entries = _workspace.FlattenXpViews()
                .Select(v => new XpComboEntry { Path = v.Path, View = v.View }).ToList();
            _suppressCombo = true;
            _xpViewCombo.ItemsSource = entries;
            _xpViewCombo.DisplayMemberPath = nameof(XpComboEntry.Path);
            if (selected != null)
                _xpViewCombo.SelectedItem = entries.FirstOrDefault(x => x.Path == selected);
            _suppressCombo = false;
        }

        private void TryApplyPendingXpView()
        {
            if (_pendingXpViewPath == null)
                return;
            var entry = (_xpViewCombo.ItemsSource as System.Collections.Generic.IEnumerable<XpComboEntry>)?
                .FirstOrDefault(x => x.Path == _pendingXpViewPath);
            if (entry == null)
                return;
            _pendingXpViewPath = null;
            _suppressCombo = true;
            _xpViewCombo.SelectedItem = entry;
            _suppressCombo = false;
            ApplyXpView(entry);
        }

        private class XpComboEntry
        {
            public string Path { get; set; }
            public Mirenzu.ViewModels.XpViewViewModel View { get; set; }
        }

        private void XpViewSelected(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressCombo || !(_xpViewCombo.SelectedItem is XpComboEntry entry))
                return;
            ApplyXpView(entry);
        }

        private void ApplyXpView(XpComboEntry entry)
        {
            var cameras = _workspace.ResolveXpViewCameras(entry.View);
            if (cameras.Count == 0)
            {
                App.Log($"Wall: XProtect view '{entry.Path}' resolved no accessible cameras");
                return;
            }
            _grid.FillWithCameras(cameras);
            _currentXpViewPath = entry.Path;
            _currentViewName = null;
            _suppressCombo = true;
            _viewCombo.SelectedItem = null;
            _suppressCombo = false;
        }

        #endregion

        /// <summary>Places the window on a specific monitor's working area.</summary>
        public void MoveToScreen(System.Windows.Forms.Screen screen)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            var area = screen.WorkingArea;
            Left = area.Left + 40;
            Top = area.Top + 40;
            Width = Math.Min(Width, area.Width - 80);
            Height = Math.Min(Height, area.Height - 80);
        }

        public void LoadLayout(ViewLayout layout)
        {
            _grid.ApplyLayout(layout);
            _currentViewName = layout.DisplayPath;
            _currentXpViewPath = null;
            _suppressCombo = true;
            _viewCombo.SelectedItem = layout;
            _xpViewCombo.SelectedItem = null;
            _suppressCombo = false;
        }

        private void ViewSelected(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressCombo || !(_viewCombo.SelectedItem is ViewLayout layout))
                return;
            LoadLayout(layout);
        }

        private void GridPresetClicked(object sender, RoutedEventArgs e)
        {
            int n = int.Parse((string)((ToggleButton)sender).Tag);
            _grid.SetGrid(n, n);
            _currentViewName = null;
            _currentXpViewPath = null;
            _g2.IsChecked = n == 2;
            _g3.IsChecked = n == 3;
            _g4.IsChecked = n == 4;
        }

        private void FullscreenClicked(object sender, RoutedEventArgs e) => ToggleFullscreen();

        private void OnKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F11)
            {
                ToggleFullscreen();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && _fullscreen)
            {
                ToggleFullscreen();
                e.Handled = true;
            }
        }

        private void ToggleFullscreen()
        {
            if (!_fullscreen) EnterFullscreen();
            else ExitFullscreen();
        }

        private void EnterFullscreen()
        {
            if (_fullscreen) return;
            _priorState = WindowState;
            _fullscreen = true;
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
            _toolbar.Visibility = Visibility.Collapsed;
        }

        private void ExitFullscreen()
        {
            if (!_fullscreen) return;
            _fullscreen = false;
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            WindowState = _priorState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
            _toolbar.Visibility = Visibility.Visible;
        }

        [System.Runtime.InteropServices.DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private void DarkTitleBar()
        {
            try
            {
                var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                int enabled = 1;
                if (DwmSetWindowAttribute(hwnd, 20, ref enabled, sizeof(int)) != 0)
                    DwmSetWindowAttribute(hwnd, 19, ref enabled, sizeof(int));
            }
            catch { }
        }
    }
}
