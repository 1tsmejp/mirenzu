using System.Linq;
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
            // the watermark is an admin policy (Tweak > Administration > Viewing station),
            // not a user toggle - just apply it and follow policy changes
            workspace.WatermarkPolicyChanged += () => Dispatcher.BeginInvoke(new System.Action(ApplyWatermark));
            workspace.Permissions.Changed += () => Dispatcher.BeginInvoke(new System.Action(SyncSequenceCamera));
            ApplyWatermark();
        }

        /// <summary>The name shown in the watermark: site login user(s), or the Windows account.</summary>
        public static string ActiveUserName(Workspace workspace)
        {
            var names = workspace.Profiles
                .Where(p => !string.IsNullOrWhiteSpace(p.Username))
                .Select(p => p.Username.Trim())
                .Distinct(System.StringComparer.OrdinalIgnoreCase)
                .ToList();
            return names.Count > 0
                ? string.Join("  ·  ", names)
                : System.Environment.UserDomainName + "\\" + System.Environment.UserName;
        }

        private void ApplyWatermark()
        {
            bool on = _workspace.Settings.PlaybackWatermark;
            _grid.SetWatermark(
                on ? ActiveUserName(_workspace) : null,
                on ? System.Environment.MachineName + "  ·  " + System.DateTime.Now.ToString("g") : null);
        }

        private void ExportClicked(object sender, RoutedEventArgs e)
        {
            var cameras = new System.Collections.Generic.List<VideoOS.Platform.Item>();
            foreach (var item in _grid.AssignedCameras())
                if (!cameras.Any(c => c.FQID.ObjectId == item.FQID.ObjectId))
                    cameras.Add(item);
            if (cameras.Count == 0)
            {
                MessageBox.Show(Window.GetWindow(this), "Put at least one camera on the playback wall first.", "Export");
                return;
            }
            cameras = cameras.Where(c => _workspace.Permissions.CanExport(c)).ToList();
            if (cameras.Count == 0)
            {
                MessageBox.Show(Window.GetWindow(this),
                    "Your role does not allow exporting from any camera on this wall.", "Export");
                return;
            }
            var cursor = _workspace.Playback.LastTimeUtc ?? System.DateTime.UtcNow;
            var dialog = new Mirenzu.Windows.ExportWindow(_workspace, cameras, _grid.SelectedTile?.Camera,
                cursor.AddMinutes(-5), cursor.AddMinutes(5))
            { Owner = Window.GetWindow(this) };
            dialog.ShowDialog();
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
            ApplyWatermark(); // refresh the date line and cover tiles added while hidden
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
            var camera = _grid.SelectedTile?.Camera;
            _playbackBar.SetSequenceCamera(camera);
            // per-camera trims: bar bookmark follows the selected camera, the export
            // button hides only when the wall has cameras and none may be exported
            _playbackBar.SetBookmarkAllowed(camera == null || _workspace.Permissions.CanBookmark(camera));
            var assigned = _grid.AssignedCameras();
            _exportButton.Visibility = assigned.Count == 0 || assigned.Any(c => _workspace.Permissions.CanExport(c))
                ? Visibility.Visible : Visibility.Collapsed;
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
