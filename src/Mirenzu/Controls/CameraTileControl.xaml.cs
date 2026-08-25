using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Mirenzu.Models;
using Mirenzu.Services;
using VideoOS.Platform;
using VideoOS.Platform.Client;
using VideoOS.Platform.Data;
using VideoOS.Platform.Messaging;
using VideoOS.Platform.UI;

namespace Mirenzu.Controls
{
    /// <summary>
    /// One cell of a camera grid: an ImageViewerWpfControl with Mirenzu overlays,
    /// an ordered camera rotation, per-tile stream selection (explicit stream or
    /// Milestone adaptive streaming), bookmarks, and a hover control bar.
    /// </summary>
    public partial class CameraTileControl : UserControl
    {
        private readonly List<Item> _cameras = new List<Item>();
        private readonly List<CameraRef> _pendingRefs = new List<CameraRef>();
        private int _activeIndex;
        private ImageViewerWpfControl _viewer;
        private FQID _playbackControllerFqid;
        private bool _connected;
        private readonly DispatcherTimer _carouselTimer = new DispatcherTimer();
        private Guid _streamOverride = Guid.Empty; // Guid.Empty = server default
        private bool _adaptiveStreaming;

        public Item Camera => _activeIndex < _cameras.Count ? _cameras[_activeIndex] : null;
        public IReadOnlyList<Item> Cameras => _cameras;
        public IReadOnlyList<CameraRef> PendingRefs => _pendingRefs;
        public bool IsEmpty => _cameras.Count == 0 && _pendingRefs.Count == 0;

        public bool IsPtzCamera =>
            Camera != null &&
            Camera.Properties.ContainsKey("PTZ") &&
            string.Compare(Camera.Properties["PTZ"], "Yes", true) == 0;

        private bool _ptzForced;
        /// <summary>PTZ controls active: auto-detected, or forced on via the tile toggle
        /// (some drivers don't report the PTZ property) - never against the role's PTZ right.</summary>
        public bool PtzEnabled => Camera != null && (_ptzForced || IsPtzCamera) && CanPtz(Camera);

        /// <summary>Per-camera permission trims (null = everything allowed).</summary>
        public PermissionService Permissions { get; set; }

        private bool CanPtz(Item camera) => Permissions == null || Permissions.CanPtz(camera);
        private bool CanPlayback(Item camera) => Permissions == null || Permissions.CanPlayback(camera);

        public Func<Item, string> SiteNameResolver { get; set; }
        public Func<Guid, bool> IsFavorite { get; set; }
        public Action<Item> ToggleFavorite { get; set; }
        /// <summary>Supplies the bookmark anchor time (playback grids return the cursor time; null = now).</summary>
        public Func<DateTime?> BookmarkTimeProvider { get; set; }

        public event EventHandler TileSelected;
        public event EventHandler CameraChanged;
        public event EventHandler MaximizeRequested;
        /// <summary>User asked to review this tile's camera in the Playback tab.</summary>
        public event Action<Item> OpenInPlaybackRequested;
        /// <summary>Corner grip is being dragged / released (grid recomputes the span).</summary>
        public event EventHandler ResizeDelta;
        public event EventHandler ResizeCompleted;

        private bool _defaultAdaptive;

        public CameraTileControl()
        {
            InitializeComponent();
            MouseEnter += (s, e) =>
            {
                _hoverBar.Visibility = IsEmpty ? Visibility.Collapsed : Visibility.Visible;
                _resizeGrip.Visibility = Visibility.Visible;
            };
            MouseLeave += (s, e) =>
            {
                _hoverBar.Visibility = Visibility.Collapsed;
                _resizeGrip.Visibility = Visibility.Collapsed;
            };
            _carouselTimer.Tick += (s, e) => AdvanceCarousel(1);
            AllowDrop = true;
            DragOver += (s, e) =>
            {
                e.Effects = e.Data.GetDataPresent("MirenzuCamera") ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            Drop += (s, e) =>
            {
                if (e.Data.GetData("MirenzuCamera") is Item dropped)
                {
                    SetCamera(dropped);
                    TileSelected?.Invoke(this, EventArgs.Empty);
                    e.Handled = true;
                }
            };
        }

        public void Setup(FQID playbackControllerFqid)
        {
            _playbackControllerFqid = playbackControllerFqid;
            // Milestone adaptive streaming is the live default (no-op for single-stream
            // cameras); playback tiles can't use it, per the ImageViewerClient sample.
            _defaultAdaptive = playbackControllerFqid == null;
            _adaptiveStreaming = _defaultAdaptive;
            // instant replay + open-in-playback only make sense on live tiles
            bool live = playbackControllerFqid == null;
            _replayButton.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
            _openPlaybackButton.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        }

        public void SetCarouselInterval(int seconds)
        {
            _carouselTimer.Interval = TimeSpan.FromSeconds(Math.Max(3, seconds));
        }

        public void SetSelected(bool selected)
        {
            _border.BorderBrush = selected
                ? (Brush)FindResource("AccentBrush")
                : (Brush)FindResource("LineBrush");
            _border.BorderThickness = new Thickness(selected ? 2 : 1);
            if (_viewer != null)
                _viewer.Selected = selected;
        }

        public void UpdateHealth(HealthLevel level)
        {
            _dot.Fill = HealthBrushes.For(level);
        }

        private string _watermarkUserText;
        private string _watermarkDetailText;

        /// <summary>Shows or hides the reviewing-user watermark overlay (null user hides it;
        /// empty tiles never show it).</summary>
        public void SetWatermark(string user, string detail)
        {
            _watermarkUserText = string.IsNullOrWhiteSpace(user) ? null : user;
            _watermarkDetailText = detail;
            ApplyWatermark();
        }

        private void ApplyWatermark()
        {
            if (_watermarkUserText == null || Camera == null)
            {
                _watermark.Visibility = Visibility.Collapsed;
                return;
            }
            _watermarkUser.Text = _watermarkUserText;
            _watermarkDetail.Text = _watermarkDetailText ?? "";
            _watermark.Visibility = Visibility.Visible;
        }

        #region Assignment

        public void SetCameras(IEnumerable<Item> cameras, IEnumerable<CameraRef> pending = null)
        {
            DisconnectViewer();
            _cameras.Clear();
            _pendingRefs.Clear();
            _cameras.AddRange(cameras.Where(c => c != null));
            if (pending != null)
                _pendingRefs.AddRange(pending);
            _activeIndex = 0;
            _streamOverride = Guid.Empty;
            _adaptiveStreaming = _defaultAdaptive;
            ShowActiveCamera();
            CameraChanged?.Invoke(this, EventArgs.Empty);
        }

        public void SetCamera(Item item) => SetCameras(new[] { item });

        public void AddCamera(Item item)
        {
            _cameras.Add(item);
            if (_cameras.Count == 1)
                ShowActiveCamera();
            else
                UpdateOverlays();
            CameraChanged?.Invoke(this, EventArgs.Empty);
        }

        public void ClearCamera()
        {
            DisconnectViewer();
            _cameras.Clear();
            _pendingRefs.Clear();
            _activeIndex = 0;
            ShowActiveCamera();
            CameraChanged?.Invoke(this, EventArgs.Empty);
        }

        public void RetryPending(Func<CameraRef, Item> resolver)
        {
            if (_pendingRefs.Count == 0)
                return;
            var resolved = new List<CameraRef>();
            foreach (var reference in _pendingRefs.ToList())
            {
                var item = resolver(reference);
                if (item != null)
                {
                    _cameras.Add(item);
                    resolved.Add(reference);
                }
            }
            if (resolved.Count > 0)
            {
                foreach (var r in resolved)
                    _pendingRefs.Remove(r);
                if (!_connected)
                    ShowActiveCamera();
                else
                    UpdateOverlays();
                CameraChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        #endregion

        #region Display lifecycle

        private void ShowActiveCamera()
        {
            _messagePanel.Visibility = Visibility.Collapsed;
            _carouselTimer.Stop();
            _resolutionText.Text = "";

            if (_cameras.Count == 0)
            {
                DisconnectViewer();
                _header.Visibility = Visibility.Collapsed;
                ApplyWatermark(); // hides it - no camera on this tile
                if (_pendingRefs.Count > 0)
                {
                    _emptyButton.Visibility = Visibility.Collapsed;
                    _messageTitle.Text = string.Join(", ", _pendingRefs.Select(p => p.Name));
                    _messageBody.Text = "Camera unavailable - site not connected";
                    _messagePanel.Visibility = Visibility.Visible;
                }
                else
                {
                    _emptyButton.Visibility = Visibility.Visible;
                }
                return;
            }

            _emptyButton.Visibility = Visibility.Collapsed;
            var item = _cameras[_activeIndex];
            try
            {
                if (_viewer == null)
                {
                    _viewer = new ImageViewerWpfControl();
                    _viewer.ImageOrPaintInfoChanged += OnImageInfoChanged;
                    _viewerHost.Children.Add(_viewer);
                }
                else if (_connected)
                {
                    _viewer.Disconnect();
                    _connected = false;
                }
                if (_inReplay)
                    ExitReplayState(sendLiveMode: true); // camera changed mid-replay: back to live
                if (_playbackControllerFqid != null)
                    _viewer.PlaybackControllerFQID = _playbackControllerFqid;
                else if (_replayFqid != null)
                    _viewer.PlaybackControllerFQID = _replayFqid; // stays live unless replay is engaged
                _viewer.CameraFQID = item.FQID;
                _viewer.EnableVisibleHeader = false;
                _viewer.EnableDigitalZoom = false;
                // Milestone's native in-video PTZ (click to steer, embedded handling)
                bool ptz = (_ptzForced ||
                            (item.Properties.ContainsKey("PTZ") &&
                             string.Compare(item.Properties["PTZ"], "Yes", true) == 0)) &&
                           CanPtz(item);
                _viewer.EnableMouseControlledPtz = ptz;
                _viewer.EnableMousePtzEmbeddedHandler = ptz;
                _viewer.StreamId = _adaptiveStreaming ? Guid.Empty : _streamOverride;
                _viewer.AdaptiveStreaming = _adaptiveStreaming;
                _viewer.Initialize();
                _viewer.Connect();
                _connected = true;
            }
            catch (Exception ex)
            {
                App.Log($"Connect camera {item.Name} failed: {ex.Message}");
                _messageTitle.Text = item.Name;
                _messageBody.Text = ex.Message;
                _messagePanel.Visibility = Visibility.Visible;
            }
            UpdateOverlays();
            if (_cameras.Count > 1 && !_carouselPaused)
                _carouselTimer.Start();
        }

        private bool _carouselPaused;

        private void PlayPauseClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            _carouselPaused = !_carouselPaused;
            if (_carouselPaused)
                _carouselTimer.Stop();
            else if (_cameras.Count > 1 && _connected)
                _carouselTimer.Start();
            UpdateOverlays();
        }

        private void OnImageInfoChanged(object sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    var size = _viewer.ImageSize;
                    if (size.Width > 0)
                        _resolutionText.Text = $"{(int)size.Width}×{(int)size.Height}";
                }
                catch { }
            }));
        }

        private void UpdateOverlays()
        {
            ApplyWatermark();
            var item = Camera;
            if (item == null)
            {
                _header.Visibility = Visibility.Collapsed;
                return;
            }
            _header.Visibility = Visibility.Visible;
            _nameText.Text = item.Name;
            _breadcrumbText.Text = SiteNameResolver?.Invoke(item) ?? "";
            _carouselIndicator.Text = $"{_activeIndex + 1}/{_cameras.Count}";
            _carouselIndicator.Visibility = _cameras.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            bool showNav = _cameras.Count > 1;
            _prevButton.Visibility = showNav ? Visibility.Visible : Visibility.Collapsed;
            _nextButton.Visibility = showNav ? Visibility.Visible : Visibility.Collapsed;
            _playPauseButton.Visibility = showNav ? Visibility.Visible : Visibility.Collapsed;
            _playPauseButton.Content = _carouselPaused ? "" : ""; // play / pause glyphs
            bool fav = IsFavorite?.Invoke(item.FQID.ObjectId) == true;
            _starButton.Content = fav ? "" : "";
            _starButton.Foreground = fav ? (Brush)FindResource("AmberBrush") : Brushes.White;

            // access-based enumeration: hover actions the role cannot use on THIS camera disappear
            bool live = _playbackControllerFqid == null;
            bool review = live && CanPlayback(item); // instant replay / open-in-playback are playback under the hood
            _replayButton.Visibility = review ? Visibility.Visible : Visibility.Collapsed;
            _openPlaybackButton.Visibility = review ? Visibility.Visible : Visibility.Collapsed;
            _bookmarkButton.Visibility = Permissions == null || Permissions.CanBookmark(item)
                ? Visibility.Visible : Visibility.Collapsed;
            _ptzButton.Visibility = CanPtz(item) ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>Re-trims the permission-gated controls (permissions load async after
        /// login; the grid calls this when they arrive).</summary>
        public void RefreshPermissions()
        {
            if (Camera == null)
                return;
            UpdateOverlays();
            if (_viewer != null)
            {
                bool ptz = PtzEnabled;
                try
                {
                    _viewer.EnableMouseControlledPtz = ptz;
                    _viewer.EnableMousePtzEmbeddedHandler = ptz;
                }
                catch (Exception ex) { App.Log("PTZ permission refresh: " + ex.Message); }
            }
        }

        private void AdvanceCarousel(int step)
        {
            if (_cameras.Count < 2 || !_connected)
                return;
            _activeIndex = (_activeIndex + step + _cameras.Count) % _cameras.Count;
            ShowActiveCamera();
            CameraChanged?.Invoke(this, EventArgs.Empty);
        }

        public void DisconnectViewer()
        {
            _carouselTimer.Stop();
            if (_viewer != null && _connected)
            {
                try { _viewer.Disconnect(); }
                catch (Exception ex) { App.Log("Viewer disconnect: " + ex.Message); }
                _connected = false;
            }
        }

        public void ReconnectViewer()
        {
            if (_cameras.Count > 0 && !_connected)
                ShowActiveCamera();
        }

        #endregion

        #region Stream selection

        private void StreamMenuClicked(object sender, RoutedEventArgs e)
        {
            var camera = Camera;
            if (camera == null)
                return;
            var menu = new ContextMenu();

            menu.Items.Add(MakeStreamMenuItem("Default stream",
                isChecked: !_adaptiveStreaming && _streamOverride == Guid.Empty,
                () => ApplyStream(Guid.Empty, adaptive: false)));
            menu.Items.Add(MakeStreamMenuItem("Adaptive (fit tile size)",
                isChecked: _adaptiveStreaming,
                () => ApplyStream(Guid.Empty, adaptive: true)));

            try
            {
                var source = new StreamDataSource(camera);
                var streams = source.GetTypes();
                if (streams != null && streams.Count > 0)
                {
                    menu.Items.Add(new Separator());
                    foreach (DataType stream in streams)
                    {
                        var id = stream.Id;
                        string label = stream.Name;
                        if (stream.Properties.ContainsKey("Default") && stream.Properties["Default"] == "Yes")
                            label += "  (default)";
                        menu.Items.Add(MakeStreamMenuItem(label,
                            isChecked: !_adaptiveStreaming && _streamOverride == id,
                            () => ApplyStream(id, adaptive: false)));
                    }
                }
            }
            catch (Exception ex)
            {
                App.Log("Stream enumeration failed: " + ex.Message);
            }

            menu.PlacementTarget = _streamButton;
            menu.IsOpen = true;
        }

        private MenuItem MakeStreamMenuItem(string header, bool isChecked, Action apply)
        {
            var mi = new MenuItem { Header = header, IsCheckable = true, IsChecked = isChecked };
            mi.Click += (s, e) => apply();
            return mi;
        }

        private void ApplyStream(Guid streamId, bool adaptive)
        {
            _streamOverride = streamId;
            _adaptiveStreaming = adaptive;
            if (_viewer == null || !_connected)
                return;
            try
            {
                // per ImageViewerClient sample: Disconnect -> set -> Connect, no re-Initialize
                _viewer.Disconnect();
                _viewer.StreamId = adaptive ? Guid.Empty : streamId;
                _viewer.AdaptiveStreaming = adaptive;
                _viewer.Connect();
            }
            catch (Exception ex)
            {
                App.Log("Stream switch failed: " + ex.Message);
            }
        }

        #endregion

        #region Bookmarks

        private void BookmarkClicked(object sender, RoutedEventArgs e)
        {
            CreateBookmarkInteractive();
        }

        /// <summary>Prompts for a name and creates a bookmark at the tile's anchor time.</summary>
        public void CreateBookmarkInteractive()
        {
            var camera = Camera;
            if (camera == null)
                return;
            DateTime anchor = BookmarkTimeProvider?.Invoke() ?? DateTime.UtcNow;
            var dialog = new Mirenzu.Windows.TextPromptWindow("Add bookmark",
                $"Bookmark on {camera.Name} at {anchor.ToLocalTime():g}:", "Bookmark")
            { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.Value))
                return;
            string header = dialog.Value.Trim();
            var fqid = camera.FQID;
            Task.Run(() =>
            {
                try
                {
                    BookmarkService.Instance.BookmarkCreate(fqid,
                        anchor.AddSeconds(-10), anchor, anchor.AddSeconds(20),
                        $"MIRENZU-{Guid.NewGuid():N}", header, "Created in MIRENZU");
                }
                catch (Exception ex)
                {
                    App.Log("Bookmark create failed: " + ex.Message);
                    Dispatcher.BeginInvoke(new Action(() =>
                        MessageBox.Show(Window.GetWindow(this),
                            "Could not create bookmark: " + ex.Message +
                            "\n\n(Bookmarks require XProtect Corporate, Expert or Professional+.)",
                            "Bookmark")));
                }
            });
        }

        #endregion

        #region UI events

        private void TileClicked(object sender, MouseButtonEventArgs e)
        {
            TileSelected?.Invoke(this, EventArgs.Empty);
        }

        private void TileDoubleClicked(object sender, MouseButtonEventArgs e)
        {
            if (!IsEmpty)
                MaximizeRequested?.Invoke(this, EventArgs.Empty);
        }

        private void MaximizeClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (!IsEmpty)
                MaximizeRequested?.Invoke(this, EventArgs.Empty);
        }

        private void PrevCameraClicked(object sender, RoutedEventArgs e) { e.Handled = true; AdvanceCarousel(-1); }
        private void NextCameraClicked(object sender, RoutedEventArgs e) { e.Handled = true; AdvanceCarousel(1); }

        private void StarClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (Camera != null && ToggleFavorite != null)
            {
                ToggleFavorite(Camera);
                UpdateOverlays();
            }
        }

        private void PickCameraClicked(object sender, RoutedEventArgs e)
        {
            TileSelected?.Invoke(this, EventArgs.Empty);
            var item = PickCamera();
            if (item != null)
                SetCamera(item);
        }

        private void AddToCarouselClicked(object sender, RoutedEventArgs e)
        {
            var item = PickCamera();
            if (item != null)
                AddCamera(item);
        }

        private Item PickCamera()
        {
            try
            {
                var picker = new ItemPickerWpfWindow
                {
                    KindsFilter = new List<Guid> { Kind.Camera },
                    SelectionMode = SelectionModeOptions.AutoCloseOnSelect,
                    Items = Configuration.Instance.GetItemsByKind(Kind.Camera)
                };
                if (picker.ShowDialog() == true)
                    return picker.SelectedItems.FirstOrDefault();
            }
            catch (Exception ex)
            {
                App.Log("Camera picker failed: " + ex.Message);
            }
            return null;
        }

        private void CloseCameraClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            ClearCamera();
        }

        #region Instant replay (Genetec-style: rewind on the live wall, snap back to live)

        private FQID _replayFqid;
        private bool _inReplay;
        private bool _replayPaused;
        private DateTime _replayTimeUtc;

        private void OpenPlaybackClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (Camera != null)
                OpenInPlaybackRequested?.Invoke(Camera);
        }

        private void InstantReplayClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            EnterReplay(30);
        }

        private void EnterReplay(int secondsBack)
        {
            if (Camera == null || _playbackControllerFqid != null || _viewer == null)
                return;
            try
            {
                if (_replayFqid == null)
                {
                    // one lazily created controller per tile -> replays are independent
                    _replayFqid = VideoOS.Platform.ClientControl.Instance.GeneratePlaybackController();
                    VideoOS.Platform.EnvironmentManager.Instance.RegisterReceiver(ReplayTimeHandler,
                        new VideoOS.Platform.Messaging.MessageIdFilter(
                            VideoOS.Platform.Messaging.MessageId.SmartClient.PlaybackCurrentTimeIndication));
                }
                if (!_inReplay)
                {
                    if (_connected)
                        _viewer.Disconnect();
                    _viewer.PlaybackControllerFQID = _replayFqid;
                    _viewer.Connect();
                    _connected = true;
                    _inReplay = true;
                    _carouselTimer.Stop(); // don't rotate away mid-review
                    _replayBar.Visibility = Visibility.Visible;
                }
                SendReplay(new VideoOS.Platform.Messaging.Message(
                    VideoOS.Platform.Messaging.MessageId.System.ModeChangeCommand, Mode.ClientPlayback));
                _replayTimeUtc = DateTime.UtcNow.AddSeconds(-secondsBack);
                ReplayGoTo(_replayTimeUtc);
                ReplayPlay();
            }
            catch (Exception ex)
            {
                App.Log("Instant replay: " + ex.Message);
            }
        }

        private void ReplayBack30Clicked(object sender, RoutedEventArgs e) { e.Handled = true; ReplayJump(-30); }
        private void ReplayBack10Clicked(object sender, RoutedEventArgs e) { e.Handled = true; ReplayJump(-10); }

        private void ReplayJump(int seconds)
        {
            if (!_inReplay) return;
            _replayTimeUtc = _replayTimeUtc.AddSeconds(seconds);
            ReplayGoTo(_replayTimeUtc);
            if (!_replayPaused)
                ReplayPlay();
        }

        private void ReplayPlayPauseClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (!_inReplay) return;
            if (_replayPaused)
                ReplayPlay();
            else
            {
                SendReplay(new VideoOS.Platform.Messaging.Message(
                    VideoOS.Platform.Messaging.MessageId.SmartClient.PlaybackCommand,
                    new PlaybackCommandData { Command = PlaybackData.PlayStop }));
                _replayPaused = true;
                _replayPlayPause.Content = ""; // play
            }
        }

        private void ReplayPlay()
        {
            SendReplay(new VideoOS.Platform.Messaging.Message(
                VideoOS.Platform.Messaging.MessageId.SmartClient.PlaybackCommand,
                new PlaybackCommandData { Command = PlaybackData.PlayForward, Speed = 1.0 }));
            _replayPaused = false;
            _replayPlayPause.Content = ""; // pause
        }

        private void ReplayGoTo(DateTime utc)
        {
            SendReplay(new VideoOS.Platform.Messaging.Message(
                VideoOS.Platform.Messaging.MessageId.SmartClient.PlaybackCommand,
                new PlaybackCommandData { Command = PlaybackData.Goto, DateTime = utc }));
        }

        private void ReplayLiveClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            ExitReplayState(sendLiveMode: true);
        }

        private void ExitReplayState(bool sendLiveMode)
        {
            if (sendLiveMode && _replayFqid != null)
                SendReplay(new VideoOS.Platform.Messaging.Message(
                    VideoOS.Platform.Messaging.MessageId.System.ModeChangeCommand, Mode.ClientLive));
            _inReplay = false;
            _replayPaused = false;
            _replayBar.Visibility = Visibility.Collapsed;
            _replayTimeText.Text = "";
            if (_cameras.Count > 1 && !_carouselPaused && _connected)
                _carouselTimer.Start();
        }

        private void SendReplay(VideoOS.Platform.Messaging.Message message)
        {
            try
            {
                VideoOS.Platform.EnvironmentManager.Instance.SendMessage(message, _replayFqid);
            }
            catch (Exception ex)
            {
                App.Log("Replay command: " + ex.Message);
            }
        }

        private object ReplayTimeHandler(VideoOS.Platform.Messaging.Message message, FQID dest, FQID sender)
        {
            if (sender != null && _replayFqid != null && sender.ObjectId == _replayFqid.ObjectId &&
                message.Data is DateTime time)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _replayTimeUtc = time;
                    if (_inReplay)
                        _replayTimeText.Text = time.ToLocalTime().ToString("HH:mm:ss");
                }));
            }
            return null;
        }

        #endregion

        private void PtzToggleClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (Camera == null)
                return;
            _ptzForced = !_ptzForced;
            _ptzButton.Foreground = _ptzForced ? (Brush)FindResource("AccentBrush") : Brushes.White;
            if (_viewer != null)
            {
                bool ptz = PtzEnabled;
                try
                {
                    _viewer.EnableMouseControlledPtz = ptz;
                    _viewer.EnableMousePtzEmbeddedHandler = ptz;
                }
                catch (Exception ex) { App.Log("PTZ toggle: " + ex.Message); }
            }
            CameraChanged?.Invoke(this, EventArgs.Empty); // grid re-evaluates the PTZ panel
        }

        private void ResizeGripDelta(object sender, System.Windows.Controls.Primitives.DragDeltaEventArgs e)
        {
            ResizeDelta?.Invoke(this, EventArgs.Empty);
        }

        private void ResizeGripCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
        {
            ResizeCompleted?.Invoke(this, EventArgs.Empty);
        }

        #endregion
    }
}
