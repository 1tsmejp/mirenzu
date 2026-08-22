using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using Mirenzu.Models;
using Mirenzu.ViewModels;
using VideoOS.Platform;

namespace Mirenzu.Services
{
    /// <summary>
    /// Application-wide state and services shared by the shell and all tab views:
    /// site connections, playback controller, monitoring, saved views, favorites, settings.
    /// </summary>
    public class Workspace
    {
        public SiteConnectionService Connections { get; } = new SiteConnectionService();
        public ProfileStore ProfileStore { get; } = new ProfileStore();
        public PlaybackService Playback { get; } = new PlaybackService();
        public MonitoringService Monitoring { get; private set; }

        public List<SiteProfile> Profiles { get; private set; } = new List<SiteProfile>();
        public ObservableCollection<SiteNodeViewModel> Sites { get; } = new ObservableCollection<SiteNodeViewModel>();

        private readonly JsonStore<List<ViewLayout>> _layoutStore = new JsonStore<List<ViewLayout>>("layouts.json");
        private readonly JsonStore<List<CameraRef>> _favoritesStore = new JsonStore<List<CameraRef>>("favorites.json");
        private readonly JsonStore<AppSettings> _settingsStore = new JsonStore<AppSettings>("settings.json");

        public ObservableCollection<ViewLayout> ViewLayouts { get; } = new ObservableCollection<ViewLayout>();
        public ObservableCollection<CameraRef> Favorites { get; } = new ObservableCollection<CameraRef>();
        public AppSettings Settings { get; private set; } = new AppSettings();

        /// <summary>Fires after any site finishes connecting (success or failure), on the UI thread.</summary>
        public event Action<SiteNodeViewModel> SiteConnected;

        public TaskCenter TaskCenter { get; private set; }

        public void Initialize(Dispatcher dispatcher)
        {
            TaskCenter = new TaskCenter(dispatcher);
            Monitoring = new MonitoringService(dispatcher);
            Playback.Initialize();

            Settings = _settingsStore.Load();
            Monitoring.IncludeMotion = Settings.ShowMotionInActivity;
            foreach (var l in _layoutStore.Load())
                ViewLayouts.Add(l);
            foreach (var f in _favoritesStore.Load())
                Favorites.Add(f);
            Profiles = ProfileStore.Load();
        }

        public async Task ConnectSavedAsync()
        {
            foreach (var profile in Profiles.ToList())
            {
                var node = await Connections.ConnectAsync(profile);
                Sites.Add(node);
                OnSiteConnected(node);
            }
        }

        public async Task<SiteNodeViewModel> AddSiteAsync(SiteProfile profile)
        {
            Profiles.Add(profile);
            ProfileStore.Save(Profiles);
            var node = await Connections.ConnectAsync(profile);
            Sites.Add(node);
            OnSiteConnected(node);
            return node;
        }

        public void RemoveSite(SiteNodeViewModel node)
        {
            StopMonitoringTree(node);
            Connections.Disconnect(node);
            Sites.Remove(node);
            if (node.Profile != null)
            {
                Profiles.Remove(node.Profile);
                ProfileStore.Save(Profiles);
            }
        }

        private void OnSiteConnected(SiteNodeViewModel node)
        {
            if (node.Status == ViewModels.SiteStatus.Connected)
                StartMonitoringTree(node);
            RefreshCameraTree();
            SiteConnected?.Invoke(node);
        }

        /// <summary>
        /// Fills each site node's TreeItems with its camera-group hierarchy, mirroring
        /// the item picker (GetItemsByKind returns folder roots, not cameras - the
        /// per-site placeholder root is unwrapped and groups recursed). Safe to call
        /// repeatedly; configuration loads lazily so this reruns on a settle timer.
        /// </summary>
        public void RefreshCameraTree()
        {
            List<Item> roots;
            try
            {
                // Both hierarchies: the physical recorder tree AND user-defined device
                // groups (incl. groups created by Tweak's bulk-by-model), like the picker
                roots = Configuration.Instance.GetItemsByKind(Kind.Camera, ItemHierarchy.Both);
            }
            catch (Exception ex)
            {
                App.Log("Camera tree refresh: " + ex.Message);
                return;
            }
            foreach (var root in Sites)
                RefreshCameraTreeNode(root, roots);
        }

        private void RefreshCameraTreeNode(SiteNodeViewModel node, List<Item> roots)
        {
            if (node.Item != null)
            {
                var serverId = node.Item.FQID.ServerId.Id;
                var nodes = new List<object>();
                foreach (var root in roots.Where(r => r.FQID.ServerId.Id == serverId))
                {
                    if (ItemTree.IsKindPlaceholder(root))
                    {
                        // per-site "Cameras" root named after the site: lift its children up a level
                        try
                        {
                            foreach (var child in root.GetChildren())
                                AddTreeNode(nodes, child, 0);
                        }
                        catch (Exception ex)
                        {
                            App.Log($"Camera tree for {node.Name}: {ex.Message}");
                        }
                    }
                    else
                    {
                        AddTreeNode(nodes, root, 0);
                    }
                }
                node.SetTreeChildren(nodes);
            }
            foreach (var child in node.Children)
                RefreshCameraTreeNode(child, roots);
        }

        private void AddTreeNode(List<object> target, Item item, int depth)
        {
            if (depth > 6)
                return;
            if (ItemTree.IsLeaf(item, Kind.Camera))
            {
                target.Add(new CameraNodeViewModel { Name = item.Name, Item = item });
                return;
            }
            var group = new GroupNodeViewModel { Name = item.Name };
            try
            {
                var groupChildren = new List<object>();
                foreach (var child in item.GetChildren())
                    AddTreeNode(groupChildren, child, depth + 1);
                foreach (var c in groupChildren)
                    group.Items.Add(c);
            }
            catch
            {
                // unreadable folder: fall through, may still be empty
            }
            if (group.Items.Count > 0)
                target.Add(group);
        }

        private void StartMonitoringTree(SiteNodeViewModel node)
        {
            if (node.Item != null && node.Status != ViewModels.SiteStatus.Failed)
                Monitoring.StartSite(node.Item);
            foreach (var child in node.Children)
                StartMonitoringTree(child);
        }

        private void StopMonitoringTree(SiteNodeViewModel node)
        {
            if (node.Item != null)
                Monitoring.StopSite(node.Item.FQID.ServerId.Id);
            foreach (var child in node.Children)
                StopMonitoringTree(child);
        }

        #region Views (saved layouts)

        public void SaveLayout(ViewLayout layout)
        {
            var existing = ViewLayouts.FirstOrDefault(v => v.Name.Equals(layout.Name, StringComparison.OrdinalIgnoreCase));
            if (existing != null)
                ViewLayouts.Remove(existing);
            ViewLayouts.Add(layout);
            _layoutStore.Save(ViewLayouts.ToList());
        }

        public void DeleteLayout(ViewLayout layout)
        {
            ViewLayouts.Remove(layout);
            _layoutStore.Save(ViewLayouts.ToList());
        }

        /// <summary>Resolves a saved camera reference; null when its site isn't connected.</summary>
        public Item ResolveCamera(CameraRef reference)
        {
            try
            {
                return Configuration.Instance.GetItem(reference.Id, Kind.Camera);
            }
            catch (Exception ex)
            {
                App.Log($"Resolve camera {reference.Name}: {ex.Message}");
                return null;
            }
        }

        #endregion

        #region Favorites

        public bool IsFavorite(Guid cameraId) => Favorites.Any(f => f.Id == cameraId);

        public void ToggleFavorite(Item camera)
        {
            var existing = Favorites.FirstOrDefault(f => f.Id == camera.FQID.ObjectId);
            if (existing != null)
                Favorites.Remove(existing);
            else
                Favorites.Add(new CameraRef { Id = camera.FQID.ObjectId, Name = camera.Name });
            _favoritesStore.Save(Favorites.ToList());
        }

        #endregion

        public void SaveSettings()
        {
            _settingsStore.Save(Settings);
            Monitoring.IncludeMotion = Settings.ShowMotionInActivity;
        }

        public void Shutdown()
        {
            Monitoring?.Shutdown();
            Playback.Shutdown();
        }
    }
}
