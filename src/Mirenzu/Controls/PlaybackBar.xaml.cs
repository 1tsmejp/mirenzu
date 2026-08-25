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
            if (string.IsNullOrWhiteSpace(_jumpBox.Text))
                _jumpBox.Text = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
            ReloadSequences();
            DrawTicks();
        }

        /// <summary>Jump to a typed local date/time; re-centers the window around it if outside.</summary>
        private void JumpClicked(object sender, RoutedEventArgs e)
        {
            if (!DateTime.TryParse(_jumpBox.Text, out var local))
            {
                _jumpBox.Text = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                return;
            }
            var utc = DateTime.SpecifyKind(local, DateTimeKind.Local).ToUniversalTime();
            if (utc < _windowStartUtc || utc > _windowEndUtc)
            {
                var half = TimeSpan.FromTicks((_windowEndUtc - _windowStartUtc).Ticks / 2);
                _windowStartUtc = utc - half;
                _windowEndUtc = utc + half;
                ReloadSequences();
                DrawTicks();
            }
            _playback.GoTo(utc);
            _speedText.Text = "";
        }

        private void JumpBoxKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                JumpClicked(sender, null);
                e.Handled = true;
            }
        }

        /// <summary>Bookmark hook filled by PlaybackView (needs the selected tile's camera).</summary>
        public event EventHandler BookmarkRequested;

        /// <summary>Trims the bookmark button when the selected camera's role lacks BookmarkAdd.</summary>
        public void SetBookmarkAllowed(bool allowed)
        {
            _bookmarkButton.Visibility = allowed ? Visibility.Visible : Visibility.Collapsed;
        }

        private void BookmarkClicked(object sender, RoutedEventArgs e)
        {
            BookmarkRequested?.Invoke(this, EventArgs.Empty);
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

        private void TicksCanvasSized(object sender, SizeChangedEventArgs e)
        {
            DrawTicks();
        }

        /// <summary>Clickable time ticks under the slider (e.g. every 3h on a 24h window).</summary>
        private void DrawTicks()
        {
            _ticksCanvas.Children.Clear();
            double width = _ticksCanvas.ActualWidth;
            var window = _windowEndUtc - _windowStartUtc;
            if (width <= 0 || window.Ticks <= 0)
                return;

            TimeSpan interval =
                window.TotalHours <= 1 ? TimeSpan.FromMinutes(15) :
                window.TotalHours <= 6 ? TimeSpan.FromHours(1) :
                window.TotalHours <= 24 ? TimeSpan.FromHours(3) :
                TimeSpan.FromDays(1);
            bool daily = interval >= TimeSpan.FromDays(1);

            // first tick: interval-aligned local time at or after the window start
            var localStart = _windowStartUtc.ToLocalTime();
            DateTime aligned;
            if (daily)
            {
                aligned = localStart.Date.AddDays(1);
            }
            else
            {
                long timeOfDay = localStart.TimeOfDay.Ticks;
                long remainder = timeOfDay % interval.Ticks;
                aligned = localStart.Date + TimeSpan.FromTicks(remainder == 0 ? timeOfDay : timeOfDay - remainder + interval.Ticks);
            }

            var dimBrush = (Brush)FindResource("TextDimBrush");
            for (var t = aligned; t.ToUniversalTime() < _windowEndUtc; t = t + interval)
            {
                var utc = t.ToUniversalTime();
                if (utc <= _windowStartUtc)
                    continue;
                double x = (utc - _windowStartUtc).Ticks / (double)window.Ticks * width;

                var line = new System.Windows.Shapes.Rectangle { Width = 1, Height = 5, Fill = dimBrush };
                Canvas.SetLeft(line, x);
                Canvas.SetTop(line, 0);
                _ticksCanvas.Children.Add(line);

                var label = new TextBlock
                {
                    Text = daily ? t.ToString("ddd d") : t.ToString("HH:mm"),
                    FontSize = 9.5,
                    Foreground = dimBrush,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = "Jump to " + t.ToString("g")
                };
                var target = utc;
                label.MouseLeftButtonUp += (s, e2) => { _playback.GoTo(target); _speedText.Text = ""; };
                Canvas.SetLeft(label, x - 14);
                Canvas.SetTop(label, 5);
                _ticksCanvas.Children.Add(label);
            }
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
