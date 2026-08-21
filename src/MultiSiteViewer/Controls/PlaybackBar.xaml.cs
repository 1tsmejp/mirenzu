using System;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MultiSiteViewer.Services;

namespace MultiSiteViewer.Controls
{
    /// <summary>
    /// Transport controls plus a timeline slider mapped over a selectable
    /// time window ending "now". Dragging the slider jumps playback (Goto).
    /// </summary>
    public partial class PlaybackBar : UserControl
    {
        private PlaybackService _playback;
        private DateTime _windowStartUtc;
        private DateTime _windowEndUtc;
        private bool _dragging;

        public PlaybackBar()
        {
            InitializeComponent();
        }

        public void Attach(PlaybackService playback)
        {
            _playback = playback;
            _playback.CurrentTimeChanged += OnPlaybackTime;
            ResetWindow();
        }

        /// <summary>Re-anchors the timeline window to end at the current time.</summary>
        public void ResetWindow()
        {
            int hours = 24;
            if (_windowCombo.SelectedItem is ComboBoxItem item && item.Tag is string tag)
                hours = int.Parse(tag);
            _windowEndUtc = DateTime.UtcNow;
            _windowStartUtc = _windowEndUtc.AddHours(-hours);
            _timeline.Value = _timeline.Maximum;
            _timeText.Text = "";
            _speedText.Text = "";
        }

        private void WindowChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_playback != null)
                ResetWindow();
        }

        private void ForwardClicked(object sender, System.Windows.RoutedEventArgs e)
        {
            var speed = _playback.PlayForward();
            _speedText.Text = "x" + speed;
        }

        private void ReverseClicked(object sender, System.Windows.RoutedEventArgs e)
        {
            var speed = _playback.PlayReverse();
            _speedText.Text = "-x" + speed;
        }

        private void StopClicked(object sender, System.Windows.RoutedEventArgs e)
        {
            _playback.Stop();
            _speedText.Text = "";
        }

        private void TimelineDragStarted(object sender, DragStartedEventArgs e)
        {
            _dragging = true;
        }

        private void TimelineDragCompleted(object sender, DragCompletedEventArgs e)
        {
            _dragging = false;
            var fraction = _timeline.Value / _timeline.Maximum;
            var target = _windowStartUtc + TimeSpan.FromTicks((long)((_windowEndUtc - _windowStartUtc).Ticks * fraction));
            _playback.GoTo(target);
            _speedText.Text = "";
        }

        private void OnPlaybackTime(DateTime utcTime)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                var local = utcTime.ToLocalTime();
                _timeText.Text = local.ToShortDateString() + "  " + local.ToLongTimeString();
                if (!_dragging && _windowEndUtc > _windowStartUtc)
                {
                    var fraction = (utcTime - _windowStartUtc).Ticks / (double)(_windowEndUtc - _windowStartUtc).Ticks;
                    _timeline.Value = Math.Max(0, Math.Min(1, fraction)) * _timeline.Maximum;
                }
            }));
        }
    }
}
