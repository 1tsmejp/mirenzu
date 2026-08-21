using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using VideoOS.Platform;
using VideoOS.Platform.Client;
using VideoOS.Platform.UI;

namespace MultiSiteViewer.Controls
{
    /// <summary>
    /// One cell of the camera grid: hosts an ImageViewerWpfControl with
    /// empty / error / hover-action overlays and manages the connect lifecycle.
    /// </summary>
    public partial class CameraTileControl : UserControl
    {
        private ImageViewerWpfControl _viewer;
        private FQID _playbackControllerFqid;
        private bool _connected;

        public Item Camera { get; private set; }

        public bool IsPtzCamera =>
            Camera != null &&
            Camera.Properties.ContainsKey("PTZ") &&
            string.Compare(Camera.Properties["PTZ"], "Yes", true) == 0;

        /// <summary>Raised when the user clicks anywhere in the tile.</summary>
        public event EventHandler TileSelected;
        /// <summary>Raised after the tile's camera is set, replaced or cleared.</summary>
        public event EventHandler CameraChanged;

        public CameraTileControl()
        {
            InitializeComponent();
            MouseEnter += (s, e) => _hoverActions.Visibility = Camera != null ? Visibility.Visible : Visibility.Collapsed;
            MouseLeave += (s, e) => _hoverActions.Visibility = Visibility.Collapsed;
        }

        public void Setup(FQID playbackControllerFqid)
        {
            _playbackControllerFqid = playbackControllerFqid;
        }

        public void SetSelected(bool selected)
        {
            _border.BorderBrush = selected ? Brushes.SteelBlue : new SolidColorBrush(Color.FromRgb(0x40, 0x40, 0x40));
            if (_viewer != null)
                _viewer.Selected = selected;
        }

        private void TileClicked(object sender, MouseButtonEventArgs e)
        {
            TileSelected?.Invoke(this, EventArgs.Empty);
        }

        private void PickCameraClicked(object sender, RoutedEventArgs e)
        {
            TileSelected?.Invoke(this, EventArgs.Empty);
            try
            {
                var picker = new ItemPickerWpfWindow
                {
                    KindsFilter = new List<Guid> { Kind.Camera },
                    SelectionMode = SelectionModeOptions.AutoCloseOnSelect,
                    Items = Configuration.Instance.GetItemsByKind(Kind.Camera)
                };
                if (picker.ShowDialog() == true)
                {
                    var item = picker.SelectedItems.FirstOrDefault();
                    if (item != null)
                        SetCamera(item);
                }
            }
            catch (Exception ex)
            {
                App.Log("Camera picker failed: " + ex.Message);
                ShowError("Could not open camera picker: " + ex.Message);
            }
        }

        private void CloseCameraClicked(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            ClearCamera();
        }

        public void SetCamera(Item item)
        {
            DisconnectViewer();
            Camera = item;
            _errorText.Visibility = Visibility.Collapsed;
            _emptyButton.Visibility = Visibility.Collapsed;
            try
            {
                if (_viewer == null)
                {
                    _viewer = new ImageViewerWpfControl();
                    _viewerHost.Children.Add(_viewer);
                }
                if (_playbackControllerFqid != null)
                    _viewer.PlaybackControllerFQID = _playbackControllerFqid;
                _viewer.CameraFQID = item.FQID;
                _viewer.EnableVisibleHeader = true;
                _viewer.EnableDigitalZoom = false;
                _viewer.Initialize();
                _viewer.Connect();
                _connected = true;
            }
            catch (Exception ex)
            {
                App.Log($"Connect camera {item.Name} failed: {ex.Message}");
                ShowError($"Cannot show {item.Name}:\n{ex.Message}");
            }
            CameraChanged?.Invoke(this, EventArgs.Empty);
        }

        public void ClearCamera()
        {
            DisconnectViewer();
            Camera = null;
            _errorText.Visibility = Visibility.Collapsed;
            _emptyButton.Visibility = Visibility.Visible;
            CameraChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Stops streaming without forgetting the assigned camera (used when the tile is hidden).</summary>
        public void DisconnectViewer()
        {
            if (_viewer != null && _connected)
            {
                try { _viewer.Disconnect(); }
                catch (Exception ex) { App.Log("Viewer disconnect: " + ex.Message); }
                _connected = false;
            }
        }

        /// <summary>Resumes streaming for a previously assigned camera (used when the tile becomes visible again).</summary>
        public void ReconnectViewer()
        {
            if (Camera != null && !_connected)
                SetCamera(Camera);
        }

        private void ShowError(string message)
        {
            _errorText.Text = message;
            _errorText.Visibility = Visibility.Visible;
        }
    }
}
