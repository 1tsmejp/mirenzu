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
        private bool _suppressCombo;

        public event EventHandler WallClosed;

        public WallWindow(Workspace workspace)
        {
            _workspace = workspace;
            InitializeComponent();
            _grid.Initialize(workspace, null); // live wall
            _grid.SetGrid(2, 2);
            _viewCombo.ItemsSource = workspace.ViewLayouts;
            Closed += (s, e) => { _grid.SetActive(false); WallClosed?.Invoke(this, EventArgs.Empty); };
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
                ViewName = _currentViewName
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
                var layout = _workspace.ViewLayouts.FirstOrDefault(v => v.Name == state.ViewName);
                if (layout != null)
                    LoadLayout(layout);
            }
            if (state.Fullscreen)
                Loaded += (s, e) => EnterFullscreen();
        }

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
            _currentViewName = layout.Name;
            _suppressCombo = true;
            _viewCombo.SelectedItem = layout;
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
