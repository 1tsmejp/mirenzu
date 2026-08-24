using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Mirenzu.Views;

namespace Mirenzu.Windows
{
    /// <summary>
    /// Collects every setting the single-camera Tweak editor exposes and applies it
    /// to all cameras of a model group: typed general/recording fields, driver
    /// stream settings (values loaded from a reference camera, matched per stream
    /// index by display key on apply) and stream-usage rows (matched by position).
    /// </summary>
    public partial class BulkApplyWindow : Window
    {
        public class StreamSettingChange
        {
            public int StreamIndex { get; set; }
            public string DisplayKey { get; set; }
            public string Value { get; set; }
        }

        public class UsageApply
        {
            public int Index { get; set; }
            public string StreamName { get; set; }
            public string LiveMode { get; set; }
            public bool LiveDefault { get; set; }
            public bool Record { get; set; }
            public bool DefaultPlayback { get; set; }
            public bool UseEdge { get; set; }
        }

        public class UsagePick
        {
            public StreamUsageRow Row { get; set; }
            public bool Apply { get; set; }
        }

        public bool? CameraEnabled { get; private set; }
        public bool? RecordingEnabled { get; private set; }
        public double? Framerate { get; private set; }
        public bool? KeyframesOnly { get; private set; }
        public int? PrebufferSeconds { get; private set; }
        public bool? ManualTimeout { get; private set; }
        public int? ManualTimeoutMinutes { get; private set; }
        public bool? EdgeStorage { get; private set; }
        public List<StreamSettingChange> StreamChanges { get; } = new List<StreamSettingChange>();
        public List<UsageApply> UsageApplies { get; } = new List<UsageApply>();

        private readonly ModelGroup _group;
        private List<StreamGroup> _streamGroups = new List<StreamGroup>();
        private List<UsagePick> _usagePicks = new List<UsagePick>();

        public BulkApplyWindow(ModelGroup group)
        {
            InitializeComponent();
            _group = group;
            _header.Text = $"{group.Model} - {group.Cameras.Count} camera(s)";
            Loaded += async (s, e) => await LoadReferenceAsync();
        }

        private async Task LoadReferenceAsync()
        {
            var reference = _group.Cameras.FirstOrDefault();
            if (reference == null)
                return;
            _loadStatus.Text = $"Loading stream settings from {reference.Name}...";
            List<StreamGroup> groups = null;
            List<StreamUsageRow> usage = null;
            await Task.Run(() =>
            {
                try { groups = TweakView.ReadStreamGroups(reference.Config, out _); }
                catch (Exception ex) { App.Log("Bulk reference streams: " + ex.Message); }
                try { usage = TweakView.ReadUsageRows(reference.Config, out _); }
                catch (Exception ex) { App.Log("Bulk reference usage: " + ex.Message); }
            });
            _streamGroups = groups ?? new List<StreamGroup>();
            _usagePicks = (usage ?? new List<StreamUsageRow>()).Select(r => new UsagePick { Row = r }).ToList();
            _bulkStreamGroups.ItemsSource = _streamGroups;
            _streamsCard.Visibility = _streamGroups.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _streamsHint.Text = $"Values loaded from {reference.Name}. Only values you edit are pushed to the other cameras.";
            _bulkUsageList.ItemsSource = _usagePicks;
            _usageCard.Visibility = _usagePicks.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _loadStatus.Text = _streamGroups.Count == 0 && _usagePicks.Count == 0
                ? "Stream settings could not be read for this model - the typed fields above still work."
                : "";
        }

        private void ApplyClicked(object sender, RoutedEventArgs e)
        {
            CameraEnabled = ThreeState(_enabledCombo);
            RecordingEnabled = ThreeState(_recCombo);
            KeyframesOnly = ThreeState(_keyCombo);
            ManualTimeout = ThreeState(_manualCombo);
            EdgeStorage = ThreeState(_edgeCombo);
            if (double.TryParse(_fpsBox.Text, NumberStyles.Any, CultureInfo.InvariantCulture, out var fps))
                Framerate = fps;
            if (int.TryParse(_prebufferBox.Text, out var prebuffer))
                PrebufferSeconds = prebuffer;
            if (int.TryParse(_manualMinutesBox.Text, out var manualMinutes))
                ManualTimeoutMinutes = manualMinutes;

            StreamChanges.Clear();
            for (int i = 0; i < _streamGroups.Count; i++)
                foreach (var row in _streamGroups[i].Rows.Where(r => r.Value != r.Original))
                    StreamChanges.Add(new StreamSettingChange
                    {
                        StreamIndex = i,
                        DisplayKey = row.DisplayKey,
                        Value = row.Value
                    });

            UsageApplies.Clear();
            for (int i = 0; i < _usagePicks.Count; i++)
            {
                if (!_usagePicks[i].Apply)
                    continue;
                var row = _usagePicks[i].Row;
                UsageApplies.Add(new UsageApply
                {
                    Index = i,
                    StreamName = row.StreamName,
                    LiveMode = row.LiveMode,
                    LiveDefault = row.LiveDefault,
                    Record = row.Record,
                    DefaultPlayback = row.DefaultPlayback,
                    UseEdge = row.UseEdge
                });
            }

            DialogResult = true;
            Close();
        }

        private static bool? ThreeState(ComboBox combo) =>
            combo.SelectedIndex == 1 ? true : combo.SelectedIndex == 2 ? (bool?)false : null;
    }
}
