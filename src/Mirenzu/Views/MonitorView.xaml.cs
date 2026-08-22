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
        }

        private readonly Dictionary<Guid, List<StorageRow>> _storageCache = new Dictionary<Guid, List<StorageRow>>();

        private async System.Threading.Tasks.Task LoadStorageAsync(MonitoredSite site)
        {
            if (_storageCache.TryGetValue(site.ServerId.Id, out var cached))
            {
                _storageList.ItemsSource = cached;
                _storageStatus.Text = cached.Count == 0 ? "No storage information available." : "";
                return;
            }
            _storageList.ItemsSource = null;
            _storageStatus.Text = "Loading storage configuration...";
            var fqid = site.SiteItem.FQID;
            var rows = await System.Threading.Tasks.Task.Run(() =>
            {
                var result = new List<StorageRow>();
                try
                {
                    var management = new VideoOS.Platform.ConfigurationItems.ManagementServer(fqid);
                    foreach (VideoOS.Platform.ConfigurationItems.RecordingServer recorder in
                             management.RecordingServerFolder.RecordingServers)
                    {
                        foreach (VideoOS.Platform.ConfigurationItems.Storage storage in
                                 recorder.StorageFolder.Storages)
                        {
                            double days = storage.RetainMinutes / 1440.0;
                            double gb = storage.MaxSize / 1024.0; // MaxSize is in MB
                            result.Add(new StorageRow
                            {
                                Recorder = recorder.Name,
                                Name = storage.Name,
                                Extra = (storage.IsDefault ? " (default)" : "") + "  " + storage.DiskPath,
                                Size = gb >= 1024 ? $"{gb / 1024.0:0.#} TB max" : $"{gb:0.#} GB max",
                                Retention = days >= 1 ? $"{days:0.#} day retention" : $"{storage.RetainMinutes} min retention"
                            });
                        }
                    }
                }
                catch (Exception ex)
                {
                    App.Log($"Storage info for {fqid.ServerId.ServerHostname}: {ex.Message}");
                }
                return result;
            });
            _storageCache[site.ServerId.Id] = rows;
            if (_selectedSite == site)
            {
                _storageList.ItemsSource = rows;
                _storageStatus.Text = rows.Count == 0 ? "No storage information available (requires configuration access)." : "";
            }
        }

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
