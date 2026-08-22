using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Mirenzu.Controls;
using Mirenzu.Models;
using Mirenzu.Services;

namespace Mirenzu.Views
{
    public partial class LiveView : UserControl
    {
        private Workspace _workspace;
        private readonly DispatcherTimer _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private readonly DispatcherTimer _viewCarousel = new DispatcherTimer();
        private int _carouselIndex;
        private bool _suppressGridEvents;

        public CameraGridControl Grid => _grid;

        public LiveView()
        {
            InitializeComponent();
            for (int i = 1; i <= CameraGridControl.MaxDim; i++)
            {
                _rowsCombo.Items.Add(i);
                _colsCombo.Items.Add(i);
            }
            _clock.Tick += (s, e) => _clockText.Text = DateTime.Now.ToLongTimeString();
            _clock.Start();
            _viewCarousel.Tick += (s, e) => AdvanceViewCarousel();
        }

        public void Initialize(Workspace workspace)
        {
            _workspace = workspace;
            _grid.Initialize(workspace, null); // live tiles: no playback controller
            _grid.GridChanged += (s, e) => SyncToolbar();
            SyncToolbar();
        }

        public void LoadLayout(ViewLayout layout)
        {
            _grid.ApplyLayout(layout);
        }

        private void SyncToolbar()
        {
            _suppressGridEvents = true;
            _rowsCombo.SelectedItem = _grid.Rows;
            _colsCombo.SelectedItem = _grid.Cols;
            _g1.IsChecked = _grid.Rows == 1 && _grid.Cols == 1;
            _g2.IsChecked = _grid.Rows == 2 && _grid.Cols == 2;
            _g3.IsChecked = _grid.Rows == 3 && _grid.Cols == 3;
            _g4.IsChecked = _grid.Rows == 4 && _grid.Cols == 4;
            _g5.IsChecked = _grid.Rows == 5 && _grid.Cols == 5;
            _g6.IsChecked = _grid.Rows == 6 && _grid.Cols == 6;
            int count = CountCameras();
            _cameraCountText.Text = count == 1 ? "1 camera" : count + " cameras";
            _suppressGridEvents = false;
        }

        private int CountCameras() => _grid.CountAssignedTiles();

        private void GridPresetClicked(object sender, RoutedEventArgs e)
        {
            if (_suppressGridEvents) return;
            var parts = ((string)((ToggleButton)sender).Tag).Split(',');
            _grid.SetGrid(int.Parse(parts[0]), int.Parse(parts[1]));
        }

        private void CustomGridChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressGridEvents || _rowsCombo.SelectedItem == null || _colsCombo.SelectedItem == null)
                return;
            _grid.SetGrid((int)_rowsCombo.SelectedItem, (int)_colsCombo.SelectedItem);
        }

        /// <summary>Video-wall mode: hide the toolbar and bottom bar, grid only.</summary>
        public void SetChromeVisible(bool visible)
        {
            var vis = visible ? Visibility.Visible : Visibility.Collapsed;
            _toolbar.Visibility = vis;
            _bottomBar.Visibility = vis;
        }

        private void FullscreenClicked(object sender, RoutedEventArgs e)
        {
            (Window.GetWindow(this) as MainWindow)?.ToggleFullscreen();
        }

        private void OpenWallClicked(object sender, RoutedEventArgs e)
        {
            (Window.GetWindow(this) as MainWindow)?.OpenWallWindow();
        }

        private void SaveViewClicked(object sender, RoutedEventArgs e)
        {
            var dialog = new Windows.TextPromptWindow("Save view", "View name:")
            {
                Owner = Window.GetWindow(this)
            };
            if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.Value))
            {
                _workspace.SaveLayout(_grid.CaptureLayout(dialog.Value.Trim()));
            }
        }

        #region View carousel

        private void CarouselToggled(object sender, RoutedEventArgs e)
        {
            if (_workspace == null) return;
            if (_carouselToggle.IsChecked == true && _workspace.ViewLayouts.Count > 0)
            {
                _viewCarousel.Interval = TimeSpan.FromSeconds(Math.Max(5, _workspace.Settings.ViewCarouselSeconds));
                _carouselIndex = 0;
                _viewCarousel.Start();
                AdvanceViewCarousel();
            }
            else
            {
                _viewCarousel.Stop();
            }
        }

        private void AdvanceViewCarousel()
        {
            if (_workspace.ViewLayouts.Count == 0)
            {
                _viewCarousel.Stop();
                _carouselToggle.IsChecked = false;
                return;
            }
            var layout = _workspace.ViewLayouts[_carouselIndex % _workspace.ViewLayouts.Count];
            _carouselIndex++;
            _grid.ApplyLayout(layout);
        }

        public void StopViewCarousel()
        {
            _viewCarousel.Stop();
            _carouselToggle.IsChecked = false;
        }

        #endregion
    }
}
