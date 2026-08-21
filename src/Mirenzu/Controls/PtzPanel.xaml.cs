using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Mirenzu.Services;
using VideoOS.Platform;
using VideoOS.Platform.Messaging;

namespace Mirenzu.Controls
{
    /// <summary>
    /// PTZ pad for the selected camera. A click sends a single proven step command;
    /// holding a button past 350ms switches to a continuous move until release.
    /// </summary>
    public partial class PtzPanel : UserControl
    {
        private const int HoldMs = 350;

        private readonly PtzService _ptz = new PtzService();
        private readonly DispatcherTimer _holdTimer = new DispatcherTimer();
        private Item _camera;
        private bool _continuousActive;
        private Action _startContinuous;
        private bool _updatingPresets;

        public PtzPanel()
        {
            InitializeComponent();
            _holdTimer.Interval = TimeSpan.FromMilliseconds(HoldMs);
            _holdTimer.Tick += (s, e) =>
            {
                _holdTimer.Stop();
                if (_camera != null && _startContinuous != null)
                {
                    Safe(_startContinuous);
                    _continuousActive = true;
                }
            };

            Wire(_btnUp, 0, 1, 0, PTZMoveCommandData.Up);
            Wire(_btnDown, 0, -1, 0, PTZMoveCommandData.Down);
            Wire(_btnLeft, -1, 0, 0, PTZMoveCommandData.Left);
            Wire(_btnRight, 1, 0, 0, PTZMoveCommandData.Right);
            Wire(_btnUpLeft, -1, 1, 0, PTZMoveCommandData.UpLeft);
            Wire(_btnUpRight, 1, 1, 0, PTZMoveCommandData.UpRight);
            Wire(_btnDownLeft, -1, -1, 0, PTZMoveCommandData.DownLeft);
            Wire(_btnDownRight, 1, -1, 0, PTZMoveCommandData.DownRight);
            Wire(_btnZoomIn, 0, 0, 1, PTZMoveCommandData.ZoomIn);
            Wire(_btnZoomOut, 0, 0, -1, PTZMoveCommandData.ZoomOut);
        }

        public void SetCamera(Item camera)
        {
            _camera = camera;
            IsEnabled = camera != null;
            _updatingPresets = true;
            _presetsCombo.ItemsSource = camera != null ? _ptz.GetPresets(camera) : null;
            _presetsCombo.SelectedItem = null;
            _updatingPresets = false;
        }

        private void Wire(Button button, int pan, int tilt, int zoom, string step)
        {
            button.PreviewMouseLeftButtonDown += (s, e) =>
            {
                if (_camera == null || _locked) return;
                _continuousActive = false;
                _startContinuous = () => _ptz.StartContinuous(_camera.FQID, pan, tilt, zoom, _speed);
                _holdTimer.Start();
                button.CaptureMouse();
            };
            button.PreviewMouseLeftButtonUp += (s, e) =>
            {
                if (_camera == null || _locked) return;
                button.ReleaseMouseCapture();
                _holdTimer.Stop();
                if (_continuousActive)
                {
                    Safe(() => _ptz.StopContinuous(_camera.FQID));
                    _continuousActive = false;
                }
                else
                {
                    // short press: single step move (the sample-proven command)
                    Safe(() => _ptz.Step(_camera.FQID, step));
                }
                e.Handled = true;
            };
            button.MouseLeave += (s, e) =>
            {
                if (_camera == null || !button.IsMouseCaptured) return;
                button.ReleaseMouseCapture();
                _holdTimer.Stop();
                if (_continuousActive)
                {
                    Safe(() => _ptz.StopContinuous(_camera.FQID));
                    _continuousActive = false;
                }
            };
        }

        private double _speed = 0.6;
        private bool _locked;

        private void SpeedChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            _speed = e.NewValue;
            if (_speedLabel != null)
                _speedLabel.Text = (int)Math.Round(_speed * 100) + "%";
        }

        private void LockChanged(object sender, RoutedEventArgs e)
        {
            _locked = _lockToggle.IsChecked == true;
            _pad.IsEnabled = !_locked;
            _zoomRow.IsEnabled = !_locked;
            _presetsCombo.IsEnabled = !_locked;
        }

        private void PresetSelected(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingPresets || _camera == null || _locked) return;
            if (_presetsCombo.SelectedItem is Item preset)
                Safe(() => _ptz.ActivatePreset(preset));
        }

        private static void Safe(Action action)
        {
            try { action(); }
            catch (Exception ex) { App.Log("PTZ command failed: " + ex.Message); }
        }
    }
}
