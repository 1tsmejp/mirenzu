using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Mirenzu.Services;

namespace Mirenzu.Views
{
    public partial class MonitorView : UserControl
    {
        public class OfflineRow
        {
            public string Site { get; set; }
            public string Name { get; set; }
            public string State { get; set; }
        }

        private Workspace _workspace;
        private ListCollectionView _activityView;
        private MonitoredSite _selectedSite;

        /// <summary>User clicked a camera in a monitoring list; open it in the Tweak tab.</summary>
        public event Action<Guid> CameraTweakRequested;

        private void CameraRowClicked(object sender, MouseButtonEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is MonitoredItem item && item.Kind == VideoOS.Platform.Kind.Camera)
                CameraTweakRequested?.Invoke(item.Key);
        }

        public MonitorView()
        {
            InitializeComponent();
        }

        public void Initialize(Workspace workspace)
        {
            _workspace = workspace;
            _siteCards.ItemsSource = workspace.Monitoring.Sites;

            _activityView = new ListCollectionView(workspace.Monitoring.Activity)
            {
                Filter = ActivityFilter
            };
            _activityList.ItemsSource = _activityView;

            workspace.Monitoring.Changed += RefreshStats;
            RefreshStats();
        }

        private bool ActivityFilter(object o)
        {
            if (!(o is ActivityEntry entry))
                return false;
            if (_criticalOnlyCheck.IsChecked == true && entry.Level != HealthLevel.Down)
                return false;
            if (_selectedSite != null && entry.SiteName != _selectedSite.Name)
                return false;
            return true;
        }

        private void ActivityFilterChanged(object sender, RoutedEventArgs e)
        {
            _activityView?.Refresh();
        }

        private void RefreshStats()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                var m = _workspace.Monitoring;
                _statSites.Text = m.Sites.Count.ToString();
                _statCameras.Text = m.TotalCameras.ToString();
                _statWarnings.Text = m.WarningSites.ToString();
                _statOffline.Text = m.OfflineCameras.ToString();
                if (_offlinePanel.Visibility == Visibility.Visible)
                    RefreshOfflineList();
                if (_selectedSite != null)
                    RefreshDetailHeader();
            }));
        }

        #region Offline drill-down

        private void OfflineCardClicked(object sender, MouseButtonEventArgs e)
        {
            _offlinePanel.Visibility = _offlinePanel.Visibility == Visibility.Visible
                ? Visibility.Collapsed : Visibility.Visible;
            if (_offlinePanel.Visibility == Visibility.Visible)
                RefreshOfflineList();
        }

        private void RefreshOfflineList()
        {
            var rows = new List<OfflineRow>();
            foreach (var site in _workspace.Monitoring.Sites)
            {
                if (!site.ManagementReachable)
                    rows.Add(new OfflineRow { Site = site.Name, Name = site.Name, State = "Server Not Responding" });
                foreach (var item in site.Items.Values.Where(i => i.Level == HealthLevel.Down).OrderBy(i => i.Name))
                    rows.Add(new OfflineRow { Site = site.Name, Name = item.Name, State = item.RawState });
            }
            _offlineList.ItemsSource = rows;
            _offlineEmptyText.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        #endregion

        #region Site drill-down

        private void SiteCardClicked(object sender, MouseButtonEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is MonitoredSite site)
                ShowSiteDetail(site);
        }

        private void ShowSiteDetail(MonitoredSite site)
        {
            _selectedSite = site;
            _overviewPanel.Visibility = Visibility.Collapsed;
            _detailPanel.Visibility = Visibility.Visible;
            _detailCameras.ItemsSource = null;
            _detailCameras.SetBinding(ItemsControl.ItemsSourceProperty,
                new Binding(nameof(MonitoredSite.CamerasView)) { Source = site });
            RefreshDetailHeader();
            _activityTitle.Text = site.Name;
            _activityView.Refresh();
            _ = LoadStorageAsync(site);
        }

        #region Storage & retention

        public class StorageRow
        {
            public string Recorder { get; set; }
            public string Name { get; set; }
            public string Extra { get; set; }
            public string Size { get; set; }
            public string Retention { get; set; }
            // live drive usage (filled from the recorder Status API when reachable)
            public bool HasUsage { get; set; }
            public double UsagePercent { get; set; }
            public string UsageText { get; set; }
            public System.Windows.Media.Brush UsageBrush { get; set; }
            public Visibility UsageVisibility => HasUsage ? Visibility.Visible : Visibility.Collapsed;

            internal Guid StorageId;
            internal string RecorderUri;
            internal long UsedBytes;
            internal long FreeBytes;
        }

        // config walk is slow, so it is cached per site; live usage refreshes on every open
        private readonly Dictionary<Guid, List<StorageRow>> _storageCache = new Dictionary<Guid, List<StorageRow>>();
        private int _storageLoadToken;

        private async System.Threading.Tasks.Task LoadStorageAsync(MonitoredSite site)
        {
            int token = ++_storageLoadToken;
            var fqid = site.SiteItem.FQID;
            List<StorageRow> rows;
            if (_storageCache.TryGetValue(site.ServerId.Id, out var cached))
            {
                rows = cached;
                _storageList.ItemsSource = rows;
                _storageStatus.Text = rows.Count == 0
                    ? "No storage information available (requires configuration access)."
                    : "Refreshing drive usage...";
            }
            else
            {
                _storageList.ItemsSource = null;
                _storageStatus.Text = "Loading storage configuration...";
                rows = await System.Threading.Tasks.Task.Run(() => ReadStorageConfig(fqid));
                _storageCache[site.ServerId.Id] = rows;
                if (token != _storageLoadToken)
                    return;
                _storageList.ItemsSource = rows;
                _storageStatus.Text = rows.Count == 0
                    ? "No storage information available (requires configuration access)."
                    : "Reading drive usage...";
            }
            if (rows.Count == 0)
                return;

            var updated = await System.Threading.Tasks.Task.Run(() => MergeLiveUsage(fqid, rows));
            if (token != _storageLoadToken)
                return;
            _storageList.ItemsSource = null;
            _storageList.ItemsSource = updated;
            long used = updated.Where(r => r.HasUsage).Sum(r => r.UsedBytes);
            long free = updated.Where(r => r.HasUsage).Sum(r => r.FreeBytes);
            _storageStatus.Text = updated.Any(r => r.HasUsage)
                ? $"{Bytes(used)} recorded  ·  {Bytes(free)} free on the drives"
                : "Drive usage unavailable (recorder Status API not reachable from here).";
        }

        private static List<StorageRow> ReadStorageConfig(VideoOS.Platform.FQID fqid)
        {
            var result = new List<StorageRow>();
            try
            {
                var management = new VideoOS.Platform.ConfigurationItems.ManagementServer(fqid);
                foreach (VideoOS.Platform.ConfigurationItems.RecordingServer recorder in
                         management.RecordingServerFolder.RecordingServers)
                {
                    string uri = FirstNonEmpty(recorder.ActiveWebServerUri, recorder.WebServerUri);
                    foreach (VideoOS.Platform.ConfigurationItems.Storage storage in
                             recorder.StorageFolder.Storages)
                    {
                        double days = storage.RetainMinutes / 1440.0;
                        double gb = storage.MaxSize / 1024.0; // MaxSize is in MB
                        Guid.TryParse(storage.Id, out var storageId);
                        result.Add(new StorageRow
                        {
                            Recorder = recorder.Name,
                            Name = storage.Name,
                            Extra = (storage.IsDefault ? " (default)" : "") + "  " + storage.DiskPath,
                            Size = gb >= 1024 ? $"{gb / 1024.0:0.#} TB max" : $"{gb:0.#} GB max",
                            Retention = days >= 1 ? $"{days:0.#} day retention" : $"{storage.RetainMinutes} min retention",
                            StorageId = storageId,
                            RecorderUri = uri
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                App.Log($"Storage info for {fqid.ServerId.ServerHostname}: {ex.Message}");
            }
            return result;
        }

        /// <summary>Asks each recording server's Status API for per-storage used/free bytes.</summary>
        private static List<StorageRow> MergeLiveUsage(VideoOS.Platform.FQID fqid, List<StorageRow> rows)
        {
            string token = null;
            try
            {
                token = VideoOS.Platform.Login.LoginSettingsCache.GetLoginSettings(fqid.ServerId)?.Token;
            }
            catch (Exception ex) { App.Log("Storage usage token: " + ex.Message); }
            if (string.IsNullOrEmpty(token))
                return rows;

            foreach (var group in rows.Where(r => !string.IsNullOrEmpty(r.RecorderUri)).GroupBy(r => r.RecorderUri))
            {
                try
                {
                    var service = new VideoOS.Platform.SDK.Proxy.Status2.RecorderStatusService2(new Uri(group.Key));
                    var statuses = new List<VideoOS.Platform.SDK.Proxy.Status2.StorageStatus>();
                    try { statuses.AddRange(service.GetRecordingStorageStatus(token) ?? new VideoOS.Platform.SDK.Proxy.Status2.StorageStatus[0]); }
                    catch (Exception ex) { App.Log($"Recording storage status ({group.Key}): {ex.Message}"); }
                    try { statuses.AddRange(service.GetArchiveStorageStatus(token) ?? new VideoOS.Platform.SDK.Proxy.Status2.StorageStatus[0]); }
                    catch (Exception ex) { App.Log($"Archive storage status ({group.Key}): {ex.Message}"); }
                    foreach (var row in group)
                    {
                        var status = statuses.FirstOrDefault(s => s.StorageId == row.StorageId)
                                  ?? statuses.FirstOrDefault(s => string.Equals(s.Name, row.Name, StringComparison.OrdinalIgnoreCase));
                        if (status == null)
                            continue;
                        long used = (long)status.UsedSpaceInBytes;
                        long free = (long)status.FreeSpaceInBytes;
                        double total = used + (double)free;
                        row.HasUsage = true;
                        row.UsedBytes = used;
                        row.FreeBytes = free;
                        row.UsagePercent = total > 0 ? used / total * 100.0 : 0;
                        row.UsageText = $"{Bytes(used)} used  ·  {Bytes(free)} free on drive  ·  {row.UsagePercent:0}%"
                                        + (status.Available ? "" : "  ·  UNAVAILABLE");
                        row.UsageBrush = !status.Available || row.UsagePercent >= 92 ? HealthBrushes.Down
                                       : row.UsagePercent >= 80 ? HealthBrushes.Warning
                                       : HealthBrushes.Up;
                    }
                }
                catch (Exception ex)
                {
                    App.Log($"Storage status ({group.Key}): {ex.Message}");
                }
            }
            return rows;
        }

        private static string Bytes(long bytes)
        {
            double gb = bytes / 1073741824.0;
            return gb >= 1024 ? $"{gb / 1024.0:0.##} TB" : $"{gb:0.#} GB";
        }

        private static string FirstNonEmpty(params string[] values) =>
            values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

        #endregion

        private void RefreshDetailHeader()
        {
            if (_selectedSite == null)
                return;
            _detailTitle.Text = _selectedSite.Name;
            _detailDot.Fill = _selectedSite.LevelBrush;
            _detailSummary.Text =
                $"{_selectedSite.CamerasUp} of {_selectedSite.CamerasTotal} cameras online  ·  {_selectedSite.StatusSummary}";
        }

        private void BackClicked(object sender, RoutedEventArgs e)
        {
            _selectedSite = null;
            _detailPanel.Visibility = Visibility.Collapsed;
            _overviewPanel.Visibility = Visibility.Visible;
            _activityTitle.Text = "Recent Activity";
            _activityView.Refresh();
        }

        #endregion
    }
}
