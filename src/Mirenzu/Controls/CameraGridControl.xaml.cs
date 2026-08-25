using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Mirenzu.Models;
using Mirenzu.Services;
using VideoOS.Platform;

namespace Mirenzu.Controls
{
    /// <summary>
    /// A camera wall: up to 6x6 tiles in an explicit Grid. Each tile is anchored
    /// to its index cell but may SPAN multiple cells (drag the corner grip),
    /// enabling asymmetric viewing patterns (one large + several small, etc.).
    /// Cells covered by a span hide their anchored tiles; occupancy is resolved
    /// in tile order so layouts stay deterministic. Maximize spans everything.
    /// No visual-tree reparenting - connected video controls never move.
    /// </summary>
    public partial class CameraGridControl : UserControl
    {
        public const int MaxDim = 6;
        private const int MaxTiles = MaxDim * MaxDim;

        private class TileSpan { public int R = 1; public int C = 1; }

        private readonly List<CameraTileControl> _tiles = new List<CameraTileControl>();
        private readonly Dictionary<CameraTileControl, TileSpan> _spans = new Dictionary<CameraTileControl, TileSpan>();
        private CameraTileControl[,] _cellOwner = new CameraTileControl[MaxDim, MaxDim];
        private Workspace _workspace;
        private CameraTileControl _selectedTile;
        private CameraTileControl _maximizedTile;
        private bool _active = true;
        private FQID _playbackControllerFqid;

        public int Rows { get; private set; } = 2;
        public int Cols { get; private set; } = 2;
        public bool IsMaximized => _maximizedTile != null;
        public CameraTileControl SelectedTile => _selectedTile;

        public event EventHandler GridChanged;
        /// <summary>Selected tile or its active camera changed.</summary>
        public event EventHandler SelectionChanged;
        /// <summary>A tile asked to review its camera in the Playback tab.</summary>
        public event Action<Item> OpenInPlayback;

        public int CountAssignedTiles() => _tiles.Take(Rows * Cols).Count(t => !t.IsEmpty);

        public CameraGridControl()
        {
            InitializeComponent();
        }

        public void Initialize(Workspace workspace, FQID playbackControllerFqid)
        {
            _workspace = workspace;
            _playbackControllerFqid = playbackControllerFqid;
            for (int i = 0; i < MaxTiles; i++)
            {
                var tile = new CameraTileControl
                {
                    Permissions = workspace.Permissions,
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
                tile.OpenInPlaybackRequested += item => OpenInPlayback?.Invoke(item);
                tile.ResizeDelta += (s, e) => HandleTileResize((CameraTileControl)s, commit: false);
                tile.ResizeCompleted += (s, e) => HandleTileResize((CameraTileControl)s, commit: true);
                _spans[tile] = new TileSpan();
                _tiles.Add(tile);
                _panel.Children.Add(tile);
            }
            _workspace.Monitoring.CameraStateChanged += OnCameraHealthChanged;
            _workspace.SiteConnected += OnSiteConnected;
            // permissions land async after login (worker thread) - re-trim every tile
            _workspace.Permissions.Changed += () => Dispatcher.BeginInvoke(new Action(() =>
            {
                foreach (var tile in _tiles)
                    tile.RefreshPermissions();
                UpdatePtzPanel();
            }));
            Apply();
        }

        public void RefreshCarouselInterval()
        {
            foreach (var tile in _tiles)
                tile.SetCarouselInterval(_workspace.Settings.TileCarouselSeconds);
        }

        /// <summary>Applies the reviewing-user watermark to every tile (null user clears it).</summary>
        public void SetWatermark(string user, string detail)
        {
            foreach (var tile in _tiles)
                tile.SetWatermark(user, detail);
        }

        /// <summary>Every camera currently assigned to a visible tile (rotations included).</summary>
        public List<Item> AssignedCameras()
        {
            var result = new List<Item>();
            for (int i = 0; i < Rows * Cols && i < _tiles.Count; i++)
                result.AddRange(_tiles[i].Cameras);
            return result;
        }

        #region Layout / geometry

        public void SetGrid(int rows, int cols)
        {
            Rows = Math.Max(1, Math.Min(MaxDim, rows));
            Cols = Math.Max(1, Math.Min(MaxDim, cols));
            _maximizedTile = null;
            ResetSpans();
            Apply();
            GridChanged?.Invoke(this, EventArgs.Empty);
        }

        private void ResetSpans()
        {
            foreach (var span in _spans.Values)
            {
                span.R = 1;
                span.C = 1;
            }
        }

        private void Apply(bool manageConnections = true)
        {
            _panel.RowDefinitions.Clear();
            _panel.ColumnDefinitions.Clear();
            for (int r = 0; r < Rows; r++)
                _panel.RowDefinitions.Add(new RowDefinition());
            for (int c = 0; c < Cols; c++)
                _panel.ColumnDefinitions.Add(new ColumnDefinition());

            _cellOwner = new CameraTileControl[Rows, Cols];
            int visible = Rows * Cols;
            for (int i = 0; i < _tiles.Count; i++)
            {
                var tile = _tiles[i];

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
                        if (_active && manageConnections)
                            tile.ReconnectViewer();
                    }
                    continue;
                }

                bool show = false;
                if (i < visible)
                {
                    int row = i / Cols, col = i % Cols;
                    if (_cellOwner[row, col] == null)
                    {
                        // clamp the desired span to the grid edge and to unoccupied cells
                        var span = _spans[tile];
                        int wantR = Math.Min(span.R, Rows - row);
                        int wantC = Math.Min(span.C, Cols - col);
                        int useR = 1, useC = 1;
                        for (int dr = 0; dr < wantR; dr++)
                        {
                            bool rowFree = true;
                            for (int dc = 0; dc < wantC; dc++)
                                if (_cellOwner[row + dr, col + dc] != null)
                                    rowFree = false;
                            if (!rowFree) break;
                            useR = dr + 1;
                        }
                        for (int dc = 0; dc < wantC; dc++)
                        {
                            bool colFree = true;
                            for (int dr = 0; dr < useR; dr++)
                                if (_cellOwner[row + dr, col + dc] != null)
                                    colFree = false;
                            if (!colFree) break;
                            useC = dc + 1;
                        }
                        for (int dr = 0; dr < useR; dr++)
                            for (int dc = 0; dc < useC; dc++)
                                _cellOwner[row + dr, col + dc] = tile;

                        Grid.SetRow(tile, row);
                        Grid.SetColumn(tile, col);
                        Grid.SetRowSpan(tile, useR);
                        Grid.SetColumnSpan(tile, useC);
                        show = true;
                    }
                }

                tile.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                if (manageConnections)
                {
                    if (show && _active)
                        tile.ReconnectViewer();
                    else if (!show)
                    {
                        tile.DisconnectViewer();
                        if (_selectedTile == tile)
                            SelectTile(null);
                    }
                }
            }
        }

        /// <summary>Corner-grip resize: size the tile's span to the cell under the mouse.</summary>
        private void HandleTileResize(CameraTileControl tile, bool commit)
        {
            if (_maximizedTile != null)
                return;
            int index = _tiles.IndexOf(tile);
            if (index >= Rows * Cols)
                return;
            int row = index / Cols, col = index % Cols;

            var pos = Mouse.GetPosition(_panel);
            double cellW = _panel.ActualWidth / Cols;
            double cellH = _panel.ActualHeight / Rows;
            if (cellW <= 0 || cellH <= 0)
                return;
            int targetRow = Math.Max(row, Math.Min(Rows - 1, (int)(pos.Y / cellH)));
            int targetCol = Math.Max(col, Math.Min(Cols - 1, (int)(pos.X / cellW)));

            var span = _spans[tile];
            int newR = targetRow - row + 1;
            int newC = targetCol - col + 1;
            if (span.R != newR || span.C != newC || commit)
            {
                span.R = newR;
                span.C = newC;
                Apply(manageConnections: commit);
                if (commit)
                    GridChanged?.Invoke(this, EventArgs.Empty);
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
            foreach (var tile in _tiles)
            {
                bool shown = tile.Visibility == Visibility.Visible;
                if (active && shown)
                    tile.ReconnectViewer();
                else if (!active)
                    tile.DisconnectViewer();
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
            // spanned layouts: land on whichever tile owns the target cell
            var owner = _cellOwner[row, col] ?? _tiles[row * Cols + col];
            SelectTile(owner);
        }

        /// <summary>Fills the wall with a camera set (e.g. a device group): picks the
        /// smallest square grid that fits; overflow becomes the last tile's rotation.</summary>
        public void FillWithCameras(List<Item> cameras)
        {
            if (cameras == null || cameras.Count == 0)
                return;
            int dim = 1;
            while (dim * dim < cameras.Count && dim < MaxDim)
                dim++;
            SetGrid(dim, dim);
            int capacity = dim * dim;
            for (int i = 0; i < capacity; i++)
            {
                if (i < Math.Min(cameras.Count, capacity))
                {
                    if (i == capacity - 1 && cameras.Count > capacity)
                        _tiles[i].SetCameras(cameras.Skip(i).ToList()); // rest rotate in the last tile
                    else
                        _tiles[i].SetCamera(cameras[i]);
                }
                else
                {
                    _tiles[i].ClearCamera();
                }
            }
            SelectTile(_tiles[0]);
            GridChanged?.Invoke(this, EventArgs.Empty);
        }

        public void AssignToSelected(Item camera)
        {
            var tile = _selectedTile ?? FirstEmptyVisibleTile() ?? _tiles[0];
            tile.SetCamera(camera);
            // rapid view building: move selection to the next empty tile
            SelectTile(NextEmptyVisibleTile(tile) ?? tile);
        }

        private CameraTileControl FirstEmptyVisibleTile()
        {
            return _tiles.FirstOrDefault(t => t.Visibility == Visibility.Visible && t.IsEmpty);
        }

        private CameraTileControl NextEmptyVisibleTile(CameraTileControl after)
        {
            int start = _tiles.IndexOf(after);
            for (int i = 1; i <= _tiles.Count; i++)
            {
                var tile = _tiles[(start + i) % _tiles.Count];
                if (tile.Visibility == Visibility.Visible && tile.IsEmpty)
                    return tile;
            }
            return null;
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
            bool showPtz = _selectedTile != null && _selectedTile.PtzEnabled;
            _ptzHost.Visibility = showPtz ? Visibility.Visible : Visibility.Collapsed;
            _ptzPanel.SetCamera(showPtz ? _selectedTile.Camera : null);
        }

        #endregion

        #region Saved layouts

        public ViewLayout CaptureLayout(string name)
        {
            var layout = new ViewLayout { Name = name, Rows = Rows, Cols = Cols };
            for (int i = 0; i < Rows * Cols; i++)
            {
                var tile = _tiles[i];
                if (tile.Visibility != Visibility.Visible && _maximizedTile == null)
                    continue; // covered by another tile's span
                if (tile.IsEmpty && _spans[tile].R == 1 && _spans[tile].C == 1)
                    continue;
                layout.Panes.Add(new PaneDef
                {
                    Row = i / Cols,
                    Col = i % Cols,
                    RowSpan = _spans[tile].R,
                    ColSpan = _spans[tile].C,
                    Cameras = tile.Cameras
                        .Select(c => new CameraRef { Id = c.FQID.ObjectId, Name = c.Name })
                        .Concat(tile.PendingRefs)
                        .ToList()
                });
            }
            return layout;
        }

        public void ApplyLayout(ViewLayout layout)
        {
            layout.EnsurePanes();
            _maximizedTile = null;
            Rows = Math.Max(1, Math.Min(MaxDim, layout.Rows));
            Cols = Math.Max(1, Math.Min(MaxDim, layout.Cols));
            ResetSpans();
            foreach (var tile in _tiles)
                tile.ClearCamera();
            foreach (var pane in layout.Panes)
            {
                if (pane.Row < 0 || pane.Row >= Rows || pane.Col < 0 || pane.Col >= Cols)
                    continue;
                var tile = _tiles[pane.Row * Cols + pane.Col];
                _spans[tile].R = Math.Max(1, pane.RowSpan);
                _spans[tile].C = Math.Max(1, pane.ColSpan);
                var resolved = new List<Item>();
                var pending = new List<CameraRef>();
                foreach (var reference in pane.Cameras)
                {
                    var item = _workspace.ResolveCamera(reference);
                    if (item != null) resolved.Add(item);
                    else pending.Add(reference);
                }
                if (resolved.Count > 0 || pending.Count > 0)
                    tile.SetCameras(resolved, pending);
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
