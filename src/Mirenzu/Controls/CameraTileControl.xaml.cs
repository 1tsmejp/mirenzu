using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Mirenzu.Models;
using Mirenzu.Services;
using VideoOS.Platform;
using VideoOS.Platform.Client;
using VideoOS.Platform.UI;

namespace Mirenzu.Controls
{
    /// <summary>
    /// One cell of a camera grid. Holds an ordered camera rotation (a single
    /// camera is just a rotation of one); shows the active camera in an
    /// ImageViewerWpfControl with Mirenzu-styled overlays. Unresolvable saved
    /// cameras render a labeled placeholder until their site connects.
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

        public Item Camera => _activeIndex < _cameras.Count ? _cameras[_activeIndex] : null;
        public IReadOnlyList<Item> Cameras => _cameras;
        public IReadOnlyList<CameraRef> PendingRefs => _pendingRefs;
        public bool IsEmpty => _cameras.Count == 0 && _pendingRefs.Count == 0;

        public bool IsPtzCamera =>
            Camera != null &&
            Camera.Properties.ContainsKey("PTZ") &&
            string.Compare(Camera.Properties["PTZ"], "Yes", true) == 0;

        /// <summary>Site-name lookup for the breadcrumb; supplied by the grid.</summary>
        public Func<Item, string> SiteNameResolver { get; set; }
        /// <summary>Favorite state lookup + toggle; supplied by the grid.</summary>
        public Func<Guid, bool> IsFavorite { get; set; }
        public Action<Item> ToggleFavorite { get; set; }

        public event EventHandler TileSelected;
        public event EventHandler CameraChanged;
        public event EventHandler MaximizeRequested;

        public CameraTileControl()
        {
            InitializeComponent();
            MouseEnter += (s, e) => _hoverActions.Visibility = IsEmpty ? Visibility.Collapsed : Visibility.Visible;
            MouseLeave += (s, e) => _hoverActions.Visibility = Visibility.Collapsed;
            _carouselTimer.Tick += (s, e) => AdvanceCarousel();
        }

        public void Setup(FQID playbackControllerFqid)
        {
            _playbackControllerFqid = playbackControllerFqid;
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
            _dot.Fill = level == HealthLevel.Up ? (Brush)FindResource("GreenBrush")
                      : level == HealthLevel.Down ? (Brush)FindResource("RedBrush")
                      : (Brush)FindResource("TextDimBrush");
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

        /// <summary>Retry unresolved saved cameras (called when a site connects).</summary>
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

            if (_cameras.Count == 0)
            {
                DisconnectViewer();
                _header.Visibility = Visibility.Collapsed;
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
                    _viewerHost.Children.Add(_viewer);
                }
                else if (_connected)
                {
                    _viewer.Disconnect();
                    _connected = false;
                }
                if (_playbackControllerFqid != null)
                    _viewer.PlaybackControllerFQID = _playbackControllerFqid;
                _viewer.CameraFQID = item.FQID;
                _viewer.EnableVisibleHeader = false;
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
            if (_cameras.Count > 1)
                _carouselTimer.Start();
        }

        private void UpdateOverlays()
        {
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
            bool fav = IsFavorite?.Invoke(item.FQID.ObjectId) == true;
            _starButton.Content = fav ? "★" : "☆";
            _starButton.Foreground = fav ? (Brush)FindResource("AmberBrush") : (Brush)FindResource("TextDimBrush");
        }

        private void AdvanceCarousel()
        {
            if (_cameras.Count < 2 || !_connected)
                return;
            _activeIndex = (_activeIndex + 1) % _cameras.Count;
            ShowActiveCamera();
            CameraChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Stops streaming without forgetting assignment (hidden tab / hidden tile).</summary>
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

        #endregion
    }
}
