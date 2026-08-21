using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using Mirenzu.Services;
using VideoOS.Platform;
using VideoOS.Platform.Data;

namespace Mirenzu.Controls
{
    /// <summary>
    /// Transport + timeline over a selectable window ending "now". Dragging jumps
    /// playback (Goto). Recorded sequences for the selected camera render as
    /// green bands under the timeline (best-effort; skipped if the query fails).
    /// </summary>
    public partial class PlaybackBar : UserControl
    {
        private PlaybackService _playback;
        private DateTime _windowStartUtc;
        private DateTime _windowEndUtc;
        private bool _dragging;
        private Item _sequenceCamera;
        private List<Tuple<DateTime, DateTime>> _sequences = new List<Tuple<DateTime, DateTime>>();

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

        public void SetDefaultWindowHours(int hours)
        {
            foreach (ComboBoxItem item in _windowCombo.Items)
            {
                if (item.Tag is string tag && int.TryParse(tag, out var h) && h == hours)
                {
                    _windowCombo.SelectedItem = item;
                    return;
                }
            }
        }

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
            ReloadSequences();
        }

        private void WindowChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_playback != null)
                ResetWindow();
        }

        #region Transport

        private void ForwardClicked(object sender, RoutedEventArgs e)
        {
            _speedText.Text = "x" + _playback.PlayForward();
        }

        private void ReverseClicked(object sender, RoutedEventArgs e)
        {
            _speedText.Text = "-x" + _playback.PlayReverse();
        }

        private void StopClicked(object sender, RoutedEventArgs e)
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

        #endregion

        #region Recorded-sequence bands

        /// <summary>Sets the camera whose recordings are drawn on the timeline.</summary>
        public void SetSequenceCamera(Item camera)
        {
            _sequenceCamera = camera;
            ReloadSequences();
        }

        private void ReloadSequences()
        {
            _sequences = new List<Tuple<DateTime, DateTime>>();
            DrawSequences();
            var camera = _sequenceCamera;
            if (camera == null)
                return;
            var windowStart = _windowStartUtc;
            var windowEnd = _windowEndUtc;

            Task.Run(() =>
            {
                var found = new List<Tuple<DateTime, DateTime>>();
                try
                {
                    var source = new SequenceDataSource(camera);
                    var window = windowEnd - windowStart;
                    List<object> data = source.GetData(windowEnd, window, 2000, TimeSpan.Zero, 0);
                    foreach (SequenceData sd in data)
                    {
                        var start = sd.EventSequence.StartDateTime;
                        var end = sd.EventSequence.EndDateTime;
                        if (end > windowStart && start < windowEnd)
                            found.Add(Tuple.Create(start < windowStart ? windowStart : start,
                                                   end > windowEnd ? windowEnd : end));
                    }
                }
                catch (Exception ex)
                {
                    App.Log("Sequence query failed: " + ex.Message);
                }
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    // only apply if the window hasn't shifted since the query started
                    if (windowStart == _windowStartUtc && windowEnd == _windowEndUtc)
                    {
                        _sequences = found;
                        DrawSequences();
                    }
                }));
            });
        }

        private void SequenceCanvasSized(object sender, SizeChangedEventArgs e)
        {
            DrawSequences();
        }

        private void DrawSequences()
        {
            _sequenceCanvas.Children.Clear();
            double width = _sequenceCanvas.ActualWidth;
            if (width <= 0 || _windowEndUtc <= _windowStartUtc)
                return;
            long windowTicks = (_windowEndUtc - _windowStartUtc).Ticks;
            var brush = (Brush)FindResource("GreenBrush");
            foreach (var seq in _sequences)
            {
                double x1 = (seq.Item1 - _windowStartUtc).Ticks / (double)windowTicks * width;
                double x2 = (seq.Item2 - _windowStartUtc).Ticks / (double)windowTicks * width;
                var rect = new Rectangle
                {
                    Width = Math.Max(1, x2 - x1),
                    Height = 6,
                    Fill = brush,
                    Opacity = 0.55,
                    RadiusX = 2,
                    RadiusY = 2
                };
                Canvas.SetLeft(rect, x1);
                _sequenceCanvas.Children.Add(rect);
            }
        }

        #endregion
    }
}
