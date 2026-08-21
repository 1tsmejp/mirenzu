using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Mirenzu.Controls;
using Mirenzu.Models;
using Mirenzu.Services;

namespace Mirenzu.Views
{
    public partial class PlaybackView : UserControl
    {
        private Workspace _workspace;

        public CameraGridControl Grid => _grid;
        public PlaybackBar Bar => _playbackBar;

        public PlaybackView()
        {
            InitializeComponent();
        }

        public void Initialize(Workspace workspace)
        {
            _workspace = workspace;
            _grid.Initialize(workspace, workspace.Playback.PlaybackControllerFQID);
            _grid.SetGrid(1, 1);
            _grid.GridChanged += (s, e) => SyncSequenceCamera();
            _grid.SelectionChanged += (s, e) => SyncSequenceCamera();
            _playbackBar.Attach(workspace.Playback);
            _playbackBar.SetDefaultWindowHours(workspace.Settings.PlaybackDefaultWindowHours);
            _playbackBar.BookmarkRequested += (s, e) => _grid.SelectedTile?.CreateBookmarkInteractive();
        }

        public void LoadLayout(ViewLayout layout)
        {
            _grid.ApplyLayout(layout);
            SyncGridButtons();
        }

        public void OnShown()
        {
            // must be re-asserted whenever the tab (and its freshly reconnected tiles) shows
            _workspace.Playback.EnsurePlaybackMode();
            _playbackBar.ResetWindow();
            SyncSequenceCamera();
        }

        /// <summary>Mirror the Live grid's cameras into this grid (used when arriving with an empty playback wall).</summary>
        public void AdoptLayout(ViewLayout layout)
        {
            if (_grid.CountAssignedTiles() == 0)
            {
                _grid.ApplyLayout(layout);
                SyncGridButtons();
            }
        }

        private void SyncSequenceCamera()
        {
            _playbackBar.SetSequenceCamera(_grid.SelectedTile?.Camera);
        }

        /// <summary>Video-wall mode: hide the toolbar and transport bar, grid only.</summary>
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

        private void GridPresetClicked(object sender, RoutedEventArgs e)
        {
            var parts = ((string)((ToggleButton)sender).Tag).Split(',');
            _grid.SetGrid(int.Parse(parts[0]), int.Parse(parts[1]));
            SyncGridButtons();
        }

        private void SyncGridButtons()
        {
            _g1.IsChecked = _grid.Rows == 1 && _grid.Cols == 1;
            _g2.IsChecked = _grid.Rows == 2 && _grid.Cols == 2;
            _g3.IsChecked = _grid.Rows == 3 && _grid.Cols == 3;
        }
    }
}
