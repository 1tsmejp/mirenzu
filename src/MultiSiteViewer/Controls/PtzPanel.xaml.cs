using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MultiSiteViewer.Services;
using VideoOS.Platform;
using VideoOS.Platform.Messaging;

namespace MultiSiteViewer.Controls
{
    /// <summary>
    /// PTZ pad for the selected camera. Press-and-hold sends a continuous move,
    /// a short click sends a single step.
    /// </summary>
    public partial class PtzPanel : UserControl
    {
        private const double Velocity = 0.5;
        private const int StepClickMs = 300;

        private readonly PtzService _ptz = new PtzService();
        private Item _camera;
        private DateTime _pressedAt;
        private bool _updatingPresets;

        public PtzPanel()
        {
            InitializeComponent();
            Wire(_btnUp, 0, Velocity, 0, PTZMoveCommandData.Up);
            Wire(_btnDown, 0, -Velocity, 0, PTZMoveCommandData.Down);
            Wire(_btnLeft, -Velocity, 0, 0, PTZMoveCommandData.Left);
            Wire(_btnRight, Velocity, 0, 0, PTZMoveCommandData.Right);
            Wire(_btnUpLeft, -Velocity, Velocity, 0, PTZMoveCommandData.UpLeft);
            Wire(_btnUpRight, Velocity, Velocity, 0, PTZMoveCommandData.UpRight);
            Wire(_btnDownLeft, -Velocity, -Velocity, 0, PTZMoveCommandData.DownLeft);
            Wire(_btnDownRight, Velocity, -Velocity, 0, PTZMoveCommandData.DownRight);
            Wire(_btnZoomIn, 0, 0, Velocity, PTZMoveCommandData.ZoomIn);
            Wire(_btnZoomOut, 0, 0, -Velocity, PTZMoveCommandData.ZoomOut);
        }

        /// <summary>Set the camera to control, or null to disable the panel.</summary>
        public void SetCamera(Item camera)
        {
            _camera = camera;
            IsEnabled = camera != null;
            _updatingPresets = true;
            _presetsCombo.ItemsSource = camera != null ? _ptz.GetPresets(camera) : null;
            _presetsCombo.SelectedItem = null;
            _updatingPresets = false;
        }

        private void Wire(System.Windows.Controls.Button button, double pan, double tilt, double zoom, string step)
        {
            button.PreviewMouseLeftButtonDown += (s, e) =>
            {
                if (_camera == null) return;
                _pressedAt = DateTime.UtcNow;
                Safe(() => _ptz.StartContinuous(_camera.FQID, pan, tilt, zoom));
                button.CaptureMouse();
            };
            button.PreviewMouseLeftButtonUp += (s, e) =>
            {
                if (_camera == null) return;
                button.ReleaseMouseCapture();
                Safe(() => _ptz.StopContinuous(_camera.FQID));
                if ((DateTime.UtcNow - _pressedAt).TotalMilliseconds < StepClickMs)
                    Safe(() => _ptz.Step(_camera.FQID, step));
                e.Handled = true;
            };
            button.MouseLeave += (s, e) =>
            {
                if (_camera == null || !button.IsMouseCaptured) return;
                button.ReleaseMouseCapture();
                Safe(() => _ptz.StopContinuous(_camera.FQID));
            };
        }

        private void PresetSelected(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingPresets || _camera == null) return;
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
