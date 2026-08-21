using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Mirenzu.Models;
using Mirenzu.Services;
using VideoOS.Platform;

namespace Mirenzu.Controls
{
    /// <summary>
    /// A camera wall: up to 4x4 tiles laid out in an explicit Grid so a tile can
    /// be "maximized" by spanning all cells (no visual-tree reparenting, which
    /// would break connected video controls). Handles selection, PTZ side panel,
    /// layout capture/apply, and monitoring-driven status dots.
    /// </summary>
    public partial class CameraGridControl : UserControl
    {
        public const int MaxDim = 4;
        private const int MaxTiles = MaxDim * MaxDim;

        private readonly List<CameraTileControl> _tiles = new List<CameraTileControl>();
        private Workspace _workspace;
        private CameraTileControl _selectedTile;
        private CameraTileControl _maximizedTile;
        private bool _active = true;

        public int Rows { get; private set; } = 2;
        public int Cols { get; private set; } = 2;
        public bool IsMaximized => _maximizedTile != null;
        public CameraTileControl SelectedTile => _selectedTile;

        public event EventHandler GridChanged;
        /// <summary>Selected tile or its active camera changed.</summary>
        public event EventHandler SelectionChanged;

        public int CountAssignedTiles() => _tiles.Take(Rows * Cols).Count(t => !t.IsEmpty);

        public CameraGridControl()
        {
            InitializeComponent();
        }

        private FQID _playbackControllerFqid;

        public void Initialize(Workspace workspace, FQID playbackControllerFqid)
        {
            _workspace = workspace;
            _playbackControllerFqid = playbackControllerFqid;
            for (int i = 0; i < MaxTiles; i++)
            {
                var tile = new CameraTileControl
                {
                    SiteNameResolver = ResolveSiteName,
                    IsFavorite = id => _workspace.IsFavorite(id),
                    ToggleFavorite = item => _workspace.ToggleFavorite(item),
                    // playback tiles anchor bookmarks at the playback cursor; live tiles use "now"
                    BookmarkTimeProvider = () => playbackControllerFqid != null ? _workspace.Playback.LastTimeUtc : null
                };
                tile.Setup(playbackControllerFqid);
                tile.SetCarouselInterval(_workspace.Settings.TileCarouselSeconds);
                tile.TileSelected += (s, e) => SelectTile((CameraTileControl)s);
                tile.CameraChanged += (s, e) => OnTileCameraChanged((CameraTileControl)s);
                tile.MaximizeRequested += (s, e) => ToggleMaximize((CameraTileControl)s);
                _tiles.Add(tile);
                _panel.Children.Add(tile);
            }
            _workspace.Monitoring.CameraStateChanged += OnCameraHealthChanged;
            _workspace.SiteConnected += OnSiteConnected;
            Apply();
        }

        public void RefreshCarouselInterval()
        {
            foreach (var tile in _tiles)
                tile.SetCarouselInterval(_workspace.Settings.TileCarouselSeconds);
        }

        #region Layout / geometry

        public void SetGrid(int rows, int cols)
        {
            Rows = Math.Max(1, Math.Min(MaxDim, rows));
            Cols = Math.Max(1, Math.Min(MaxDim, cols));
            _maximizedTile = null;
            Apply();
            GridChanged?.Invoke(this, EventArgs.Empty);
        }

        private void Apply()
        {
            _panel.RowDefinitions.Clear();
            _panel.ColumnDefinitions.Clear();
            for (int r = 0; r < Rows; r++)
                _panel.RowDefinitions.Add(new RowDefinition());
            for (int c = 0; c < Cols; c++)
                _panel.ColumnDefinitions.Add(new ColumnDefinition());

            int visible = Rows * Cols;
            for (int i = 0; i < _tiles.Count; i++)
            {
                var tile = _tiles[i];
                bool inGrid = i < visible;
                if (_maximizedTile != null)
                {
                    bool isMax = tile == _maximizedTile;
                    tile.Visibility = isMax ? Visibility.Visible : Visibility.Collapsed;
                    if (isMax)
                    {
                        Grid.SetRow(tile, 0);
                        Grid.SetColumn(tile, 0);
                        Grid.SetRowSpan(tile, Rows);
                        Grid.SetColumnSpan(tile, Cols);
                    }
                    continue;
                }
                tile.Visibility = inGrid ? Visibility.Visible : Visibility.Collapsed;
                if (inGrid)
                {
                    Grid.SetRow(tile, i / Cols);
                    Grid.SetColumn(tile, i % Cols);
                    Grid.SetRowSpan(tile, 1);
                    Grid.SetColumnSpan(tile, 1);
                    if (_active)
                        tile.ReconnectViewer();
                }
                else
                {
                    tile.DisconnectViewer();
                    if (_selectedTile == tile)
                        SelectTile(null);
                }
            }
        }

        public void ToggleMaximize(CameraTileControl tile)
        {
            _maximizedTile = _maximizedTile == tile ? null : tile;
            if (_maximizedTile != null)
                SelectTile(_maximizedTile);
            Apply();
        }

        public void RestoreFromMaximize()
        {
            if (_maximizedTile != null)
            {
                _maximizedTile = null;
                Apply();
            }
        }

        /// <summary>Connect/disconnect all visible tiles when the owning tab shows/hides.</summary>
        public void SetActive(bool active)
        {
            _active = active;
            int visible = Rows * Cols;
            for (int i = 0; i < _tiles.Count; i++)
            {
                bool shown = _maximizedTile != null ? _tiles[i] == _maximizedTile : i < visible;
                if (active && shown)
                    _tiles[i].ReconnectViewer();
                else if (!active)
                    _tiles[i].DisconnectViewer();
            }
        }

        #endregion

        #region Selection / PTZ

        public void SelectTile(CameraTileControl tile)
        {
            if (_selectedTile != null)
                _selectedTile.SetSelected(false);
            _selectedTile = tile;
            if (_selectedTile != null)
                _selectedTile.SetSelected(true);
            UpdatePtzPanel();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }

        public void MoveSelection(int dRow, int dCol)
        {
            if (_maximizedTile != null)
                return;
            int index = _selectedTile != null ? _tiles.IndexOf(_selectedTile) : 0;
            int row = index / Cols, col = index % Cols;
            if (_selectedTile == null) { row = 0; col = 0; }
            else
            {
                row = Math.Max(0, Math.Min(Rows - 1, row + dRow));
                col = Math.Max(0, Math.Min(Cols - 1, col + dCol));
            }
            SelectTile(_tiles[row * Cols + col]);
        }

        public void AssignToSelected(Item camera)
        {
            var tile = _selectedTile ?? _tiles[0];
            tile.SetCamera(camera);
            SelectTile(tile);
        }

        private void OnTileCameraChanged(CameraTileControl tile)
        {
            if (tile.Camera != null)
                tile.UpdateHealth(_workspace.Monitoring.GetCameraLevel(tile.Camera.FQID.ObjectId));
            // a freshly connected playback tile must be told the controller's mode again
            if (_playbackControllerFqid != null && tile.Camera != null)
                _workspace.Playback.EnsurePlaybackMode();
            if (tile == _selectedTile)
            {
                UpdatePtzPanel();
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        private void UpdatePtzPanel()
        {
            bool showPtz = _selectedTile != null && _selectedTile.IsPtzCamera;
            _ptzHost.Visibility = showPtz ? Visibility.Visible : Visibility.Collapsed;
            _ptzPanel.SetCamera(showPtz ? _selectedTile.Camera : null);
        }

        #endregion

        #region Saved layouts

        public ViewLayout CaptureLayout(string name)
        {
            var layout = new ViewLayout { Name = name, Rows = Rows, Cols = Cols };
            int visible = Rows * Cols;
            for (int i = 0; i < visible; i++)
            {
                var cell = _tiles[i].Cameras
                    .Select(c => new CameraRef { Id = c.FQID.ObjectId, Name = c.Name })
                    .Concat(_tiles[i].PendingRefs)
                    .ToList();
                layout.Cells.Add(cell);
            }
            return layout;
        }

        public void ApplyLayout(ViewLayout layout)
        {
            _maximizedTile = null;
            Rows = Math.Max(1, Math.Min(MaxDim, layout.Rows));
            Cols = Math.Max(1, Math.Min(MaxDim, layout.Cols));
            int visible = Rows * Cols;
            for (int i = 0; i < _tiles.Count; i++)
            {
                if (i < visible && i < layout.Cells.Count)
                {
                    var resolved = new List<Item>();
                    var pending = new List<CameraRef>();
                    foreach (var reference in layout.Cells[i])
                    {
                        var item = _workspace.ResolveCamera(reference);
                        if (item != null) resolved.Add(item);
                        else pending.Add(reference);
                    }
                    _tiles[i].SetCameras(resolved, pending);
                }
                else
                {
                    _tiles[i].ClearCamera();
                }
            }
            Apply();
            GridChanged?.Invoke(this, EventArgs.Empty);
        }

        private void OnSiteConnected(ViewModels.SiteNodeViewModel node)
        {
            foreach (var tile in _tiles)
                tile.RetryPending(reference => _workspace.ResolveCamera(reference));
        }

        #endregion

        private void OnCameraHealthChanged(Guid cameraId, HealthLevel level)
        {
            foreach (var tile in _tiles)
            {
                if (tile.Camera != null && tile.Camera.FQID.ObjectId == cameraId)
                    tile.UpdateHealth(level);
            }
        }

        private string ResolveSiteName(Item camera)
        {
            foreach (var site in _workspace.Sites)
            {
                var found = FindSiteName(site, camera.FQID.ServerId.Id);
                if (found != null)
                    return found;
            }
            return "";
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
    }
}
