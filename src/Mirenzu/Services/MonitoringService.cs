using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using VideoOS.Platform;
using VideoOS.Platform.Data;
using VideoOS.Platform.Messaging;

namespace Mirenzu.Services
{
    public enum HealthLevel { Unknown, Up, Down }

    public class MonitoredItem : INotifyPropertyChanged
    {
        private string _rawState;
        private HealthLevel _level;

        public Guid Key { get; set; }
        public FQID Fqid { get; set; }
        public string Name { get; set; }
        public Guid Kind { get; set; }
        public DateTime LastChangeUtc { get; set; }

        public string RawState { get => _rawState; set { _rawState = value; OnPropertyChanged(); } }
        public HealthLevel Level
        {
            get => _level;
            set { _level = value; OnPropertyChanged(); OnPropertyChanged(nameof(LevelBrush)); }
        }
        public System.Windows.Media.Brush LevelBrush => HealthBrushes.For(Level);

        public event PropertyChangedEventHandler PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string n = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    public class MonitoredSite : INotifyPropertyChanged
    {
        private bool _eventServerAvailable;
        private bool _managementReachable = true;

        public Item SiteItem { get; set; }
        public string Name { get; set; }
        public ServerId ServerId { get; set; }
        internal MessageCommunication Mc { get; set; }
        internal object RegNewEvent { get; set; }
        internal object RegState { get; set; }

        public Dictionary<Guid, MonitoredItem> Items { get; } = new Dictionary<Guid, MonitoredItem>();

        public bool EventServerAvailable
        {
            get => _eventServerAvailable;
            set { _eventServerAvailable = value; OnPropertyChanged(); OnPropertyChanged(nameof(StatusSummary)); }
        }

        public bool ManagementReachable
        {
            get => _managementReachable;
            set { _managementReachable = value; OnPropertyChanged(); OnPropertyChanged(nameof(StatusSummary)); }
        }

        public int CamerasTotal => Items.Values.Count(i => i.Kind == VideoOS.Platform.Kind.Camera);
        public int CamerasDown => Items.Values.Count(i => i.Kind == VideoOS.Platform.Kind.Camera && i.Level == HealthLevel.Down);
        public int CamerasUp => Items.Values.Count(i => i.Kind == VideoOS.Platform.Kind.Camera && i.Level == HealthLevel.Up);

        public string StatusSummary =>
            !ManagementReachable ? "Server not responding"
            : !EventServerAvailable ? "Monitoring unavailable"
            : CamerasTotal == 0 ? "Discovering cameras..."
            : CamerasDown > 0 ? $"{CamerasDown} camera(s) offline"
            : "All systems normal";

        /// <summary>Cameras ordered worst-first for the expandable per-site list.</summary>
        public System.Collections.Generic.IEnumerable<MonitoredItem> CamerasView =>
            Items.Values.Where(i => i.Kind == VideoOS.Platform.Kind.Camera)
                 .OrderByDescending(i => i.Level == HealthLevel.Down)
                 .ThenBy(i => i.Name);

        public HealthLevel SiteLevel =>
            !ManagementReachable ? HealthLevel.Down
            : !EventServerAvailable ? HealthLevel.Unknown
            : CamerasDown > 0 ? HealthLevel.Down
            : HealthLevel.Up;

        public System.Windows.Media.Brush LevelBrush => HealthBrushes.For(SiteLevel);

        public void RaiseCountsChanged()
        {
            OnPropertyChanged(nameof(CamerasTotal));
            OnPropertyChanged(nameof(CamerasDown));
            OnPropertyChanged(nameof(CamerasUp));
            OnPropertyChanged(nameof(StatusSummary));
            OnPropertyChanged(nameof(LevelBrush));
            OnPropertyChanged(nameof(CamerasView));
        }

        public event PropertyChangedEventHandler PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string n = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    public class ActivityEntry
    {
        public DateTime TimeUtc { get; set; }
        public string SiteName { get; set; }
        public string ItemName { get; set; }
        public string State { get; set; }
        public HealthLevel Level { get; set; }
        public string TimeText => TimeUtc.ToLocalTime().ToLongTimeString();
        public System.Windows.Media.Brush LevelBrush => HealthBrushes.For(Level);
    }

    public static class HealthBrushes
    {
        public static readonly System.Windows.Media.Brush Up =
            new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x4C, 0xB7, 0x82));
        public static readonly System.Windows.Media.Brush Down =
            new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xEB, 0x57, 0x57));
        public static readonly System.Windows.Media.Brush Unknown =
            new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x8A, 0x8F, 0x98));
        public static readonly System.Windows.Media.Brush Warning =
            new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF2, 0xC9, 0x4C));

        static HealthBrushes()
        {
            Up.Freeze(); Down.Freeze(); Unknown.Freeze(); Warning.Freeze();
        }

        public static System.Windows.Media.Brush For(HealthLevel level) =>
            level == HealthLevel.Up ? Up : level == HealthLevel.Down ? Down : Unknown;
    }

    /// <summary>
    /// Health monitoring over each site's Event Server MessageCommunication channel
    /// (pattern from Milestone's MultiSiteStatusViewer/StatusViewer samples):
    /// a ProvideCurrentStateRequest snapshot plus NewEventIndication push updates,
    /// with a management-server reachability heartbeat on the side.
    /// </summary>
    public class MonitoringService
    {
        private const int ActivityCap = 200;

        private static readonly string[] UpStates = { "Enabled", "Responding", "Server Responding" };
        private static readonly string[] DownStates = { "Disabled", "Not Responding", "Server Not Responding" };

        private readonly Dispatcher _dispatcher;
        private System.Timers.Timer _heartbeat;

        public ObservableCollection<MonitoredSite> Sites { get; } = new ObservableCollection<MonitoredSite>();
        public ObservableCollection<ActivityEntry> Activity { get; } = new ObservableCollection<ActivityEntry>();

        public bool IncludeMotion { get; set; }

        /// <summary>Aggregate state changed (drives the status pill / sidebar dots).</summary>
        public event Action Changed;
        /// <summary>Per-camera health change (drives tile status dots), on the UI thread.</summary>
        public event Action<Guid, HealthLevel> CameraStateChanged;

        public MonitoringService(Dispatcher dispatcher)
        {
            _dispatcher = dispatcher;
            _heartbeat = new System.Timers.Timer(5000) { AutoReset = true };
            _heartbeat.Elapsed += (s, e) => HeartbeatTick();
            _heartbeat.Start();
        }

        public int TotalCameras => Sites.Sum(s => s.CamerasTotal);
        public int OfflineCameras => Sites.Sum(s => s.CamerasDown);
        public int WarningSites => Sites.Count(s => s.SiteLevel != HealthLevel.Up);

        public string PillText =>
            Sites.Count == 0 ? "No sites connected"
            : WarningSites == 0 ? "All Systems Operational"
            : $"{WarningSites} site(s) need attention";

        public HealthLevel PillLevel =>
            Sites.Count == 0 ? HealthLevel.Unknown
            : Sites.Any(s => s.SiteLevel == HealthLevel.Down) ? HealthLevel.Down
            : Sites.Any(s => s.SiteLevel == HealthLevel.Unknown) ? HealthLevel.Unknown
            : HealthLevel.Up;

        public HealthLevel GetCameraLevel(Guid cameraId)
        {
            foreach (var site in Sites)
            {
                if (site.Items.TryGetValue(cameraId, out var item))
                    return item.Level;
            }
            return HealthLevel.Unknown;
        }

        public void StartSite(Item siteItem)
        {
            if (siteItem == null || Sites.Any(s => s.ServerId.Id == siteItem.FQID.ServerId.Id))
                return;

            var site = new MonitoredSite
            {
                SiteItem = siteItem,
                Name = siteItem.Name,
                ServerId = siteItem.FQID.ServerId
            };
            RefreshItemCache(site);
            Sites.Add(site);

            try
            {
                MessageCommunicationManager.Start(site.ServerId);
                site.Mc = MessageCommunicationManager.Get(site.ServerId);
                site.RegNewEvent = site.Mc.RegisterCommunicationFilter(
                    (m, d, s) => OnNewEvent(site, m),
                    new CommunicationIdFilter(MessageId.Server.NewEventIndication));
                site.RegState = site.Mc.RegisterCommunicationFilter(
                    (m, d, s) => OnStateSnapshot(site, m),
                    new CommunicationIdFilter(MessageCommunication.ProvideCurrentStateResponse));
                site.Mc.ConnectionStateChangedEvent += (s, e) => OnMcConnectionChanged(site);
                RequestSnapshot(site);
            }
            catch (Exception ex)
            {
                App.Log($"Monitoring unavailable for {site.Name}: {ex.Message}");
                site.EventServerAvailable = false;
            }
            RaiseChanged();
        }

        public void StopSite(Guid serverId)
        {
            var site = Sites.FirstOrDefault(s => s.ServerId.Id == serverId);
            if (site == null)
                return;
            try
            {
                if (site.Mc != null)
                {
                    if (site.RegNewEvent != null) site.Mc.UnRegisterCommunicationFilter(site.RegNewEvent);
                    if (site.RegState != null) site.Mc.UnRegisterCommunicationFilter(site.RegState);
                }
            }
            catch (Exception ex)
            {
                App.Log("Monitoring stop: " + ex.Message);
            }
            Sites.Remove(site);
            RaiseChanged();
        }

        public void Shutdown()
        {
            _heartbeat?.Stop();
            _heartbeat = null;
            foreach (var site in Sites.ToList())
                StopSite(site.ServerId.Id);
        }

        /// <summary>
        /// Add-only cache refresh. Item lists are often empty right after login
        /// (configuration loads lazily), so this runs again on snapshots, on a
        /// heartbeat backoff, and whenever the Monitor tab is shown.
        /// </summary>
        public void RefreshItemCache(MonitoredSite site)
        {
            try
            {
                int before = site.Items.Count;
                // GetItemsByKind returns folder roots - recurse to reach actual cameras/servers
                var cameraRoots = Configuration.Instance.GetItemsByKind(Kind.Camera, ItemHierarchy.SystemDefined)
                    .Where(c => c.FQID.ServerId.Id == site.ServerId.Id);
                foreach (var cam in ItemTree.FlattenLeaves(cameraRoots, Kind.Camera))
                    AddToCache(site, cam);
                var serverRoots = Configuration.Instance.GetItemsByKind(Kind.Server, ItemHierarchy.SystemDefined)
                    .Where(c => c.FQID.ServerId.Id == site.ServerId.Id);
                foreach (var srv in ItemTree.FlattenLeaves(serverRoots, Kind.Server))
                    AddToCache(site, srv);
                if (site.Items.Count != before)
                {
                    site.RaiseCountsChanged();
                    RaiseChanged();
                }
            }
            catch (Exception ex)
            {
                App.Log($"Monitoring item cache for {site.Name}: {ex.Message}");
            }
        }

        public void RefreshAllCaches()
        {
            foreach (var site in Sites.ToList())
                RefreshItemCache(site);
        }

        private static void AddToCache(MonitoredSite site, Item item)
        {
            if (item.FQID.ObjectId == item.FQID.Kind)
                return; // kind placeholder node
            Guid key = item.FQID.ObjectId != Guid.Empty ? item.FQID.ObjectId : item.FQID.ServerId.Id;
            if (!site.Items.ContainsKey(key))
                site.Items[key] = new MonitoredItem { Key = key, Fqid = item.FQID, Name = item.Name, Kind = item.FQID.Kind };
        }

        private void RequestSnapshot(MonitoredSite site)
        {
            try
            {
                site.Mc.TransmitMessage(new Message(MessageCommunication.ProvideCurrentStateRequest), null, null, null);
                site.EventServerAvailable = true;
            }
            catch (Exception ex)
            {
                App.Log($"Event Server unreachable for {site.Name}: {ex.Message}");
                site.EventServerAvailable = false;
            }
        }

        private void OnMcConnectionChanged(MonitoredSite site)
        {
            bool connected = false;
            try { connected = site.Mc.IsConnected; } catch { }
            _dispatcher.BeginInvoke(new Action(() =>
            {
                site.EventServerAvailable = connected;
                if (connected)
                    RequestSnapshot(site); // refresh state after reconnect
                RaiseChanged();
            }));
        }

        private object OnStateSnapshot(MonitoredSite site, Message message)
        {
            var states = message.Data as Collection<ItemState>;
            if (states == null)
                return null;
            _dispatcher.BeginInvoke(new Action(() =>
            {
                RefreshItemCache(site); // snapshot often arrives before config finished loading
                foreach (var s in states)
                    ApplyState(site, s.FQID, s.State, addActivity: false);
                site.RaiseCountsChanged();
                RaiseChanged();
            }));
            return null;
        }

        private object OnNewEvent(MonitoredSite site, Message message)
        {
            string state = null;
            FQID source = null;
            if (message.Data is EventData ed)
            {
                state = ed.EventHeader.Message;
                source = ed.EventHeader.Source?.FQID;
            }
            else if (message.Data is BaseEvent be)
            {
                state = be.EventHeader.Message;
                source = be.EventHeader.Source?.FQID;
            }
            if (state == null || source == null)
                return null;

            _dispatcher.BeginInvoke(new Action(() =>
            {
                ApplyState(site, source, state, addActivity: true);
                site.RaiseCountsChanged();
                RaiseChanged();
            }));
            return null;
        }

        private void ApplyState(MonitoredSite site, FQID fqid, string state, bool addActivity)
        {
            Guid key = fqid.ObjectId != Guid.Empty ? fqid.ObjectId : fqid.ServerId.Id;
            if (!site.Items.TryGetValue(key, out var item))
            {
                // unknown source: resolve lazily so the cache self-heals from live traffic
                try
                {
                    var resolved = Configuration.Instance.GetItem(fqid);
                    if (resolved != null && (resolved.FQID.Kind == Kind.Camera || resolved.FQID.Kind == Kind.Server))
                        AddToCache(site, resolved);
                }
                catch
                {
                    // e.g. item deleted server-side; ignore
                }
                if (!site.Items.TryGetValue(key, out item))
                    return; // still not something we track
            }

            bool isMotion = state.IndexOf("Motion", StringComparison.OrdinalIgnoreCase) >= 0;
            var level = UpStates.Contains(state) ? HealthLevel.Up
                      : DownStates.Contains(state) ? HealthLevel.Down
                      : item.Level; // transient state string: keep last health

            bool levelChanged = level != item.Level;
            item.RawState = state;
            item.Level = level;
            item.LastChangeUtc = DateTime.UtcNow;

            if (addActivity && (!isMotion || IncludeMotion))
                PushActivity(new ActivityEntry
                {
                    TimeUtc = DateTime.UtcNow,
                    SiteName = site.Name,
                    ItemName = item.Name,
                    State = state,
                    Level = level
                });

            if (levelChanged && item.Kind == Kind.Camera)
                CameraStateChanged?.Invoke(key, level);
        }

        private void PushActivity(ActivityEntry entry)
        {
            Activity.Insert(0, entry);
            while (Activity.Count > ActivityCap)
                Activity.RemoveAt(Activity.Count - 1);
        }

        private int _heartbeatCount;

        private void HeartbeatTick()
        {
            // every 6th beat (~30s): re-scan configuration for sites still showing no cameras
            if (++_heartbeatCount % 6 == 0)
            {
                _dispatcher.BeginInvoke(new Action(() =>
                {
                    foreach (var s in Sites.ToList().Where(s => s.CamerasTotal == 0))
                        RefreshItemCache(s);
                }));
            }
            foreach (var site in Sites.ToList())
            {
                bool reachable = true;
                try { reachable = VideoOS.Platform.SDK.Environment.IsServerConnected(site.ServerId.Uri); }
                catch { reachable = false; }
                if (reachable != site.ManagementReachable)
                {
                    var s = site;
                    var r = reachable;
                    _dispatcher.BeginInvoke(new Action(() =>
                    {
                        s.ManagementReachable = r;
                        PushActivity(new ActivityEntry
                        {
                            TimeUtc = DateTime.UtcNow,
                            SiteName = s.Name,
                            ItemName = s.Name,
                            State = r ? "Server Responding" : "Server Not Responding",
                            Level = r ? HealthLevel.Up : HealthLevel.Down
                        });
                        RaiseChanged();
                    }));
                }
            }
        }

        private void RaiseChanged() => Changed?.Invoke();
    }
}
