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

        #region XProtect (Smart Client) views

        /// <summary>Sidebar tree of server-side view groups/views the user can access.</summary>
        public ObservableCollection<object> XpViewTree { get; } = new ObservableCollection<object>();

        private static readonly System.Text.RegularExpressions.Regex GuidRegex =
            new System.Text.RegularExpressions.Regex(
                "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");

        /// <summary>
        /// Loads the Smart Client view groups/views accessible to the logged-in user,
        /// via ClientControl.GetViewGroupItems() - the same item-based API the Smart
        /// Client itself uses (private group + public groups, rights-filtered).
        /// </summary>
        public async System.Threading.Tasks.Task LoadXProtectViewsAsync()
        {
            var task = TaskCenter.Start("Load XProtect views", "Reading view groups...");
            var result = await System.Threading.Tasks.Task.Run(() =>
            {
                var roots = new List<object>();
                try
                {
                    var groups = VideoOS.Platform.ClientControl.Instance.GetViewGroupItems();
                    if (groups != null)
                    {
                        foreach (var group in groups)
                        {
                            var node = BuildXpNode(group, depth: 0);
                            if (node != null)
                                roots.Add(node);
                        }
                    }
                }
                catch (Exception ex)
                {
                    App.Log("XProtect views: " + ex.Message);
                }
                return roots;
            });
            XpViewTree.Clear();
            foreach (var root in result)
                XpViewTree.Add(root);
            int viewCount = CountXpViews(result);
            task.Complete($"{viewCount} view(s) accessible");
        }

        /// <summary>Builds a group node or a leaf view from an item of the view hierarchy.</summary>
        private object BuildXpNode(Item item, int depth)
        {
            if (depth > 8)
                return null;
            if (item is VideoOS.Platform.Client.ViewAndLayoutItem view)
            {
                var vm = new ViewModels.XpViewViewModel
                {
                    Name = view.Name,
                    SiteName = SiteNameForServer(view.FQID.ServerId.Id)
                };
                try
                {
                    int positions = view.Layout?.Length ?? 0;
                    for (int i = 0; i < positions; i++)
                    {
                        var candidates = new List<Guid>();
                        string config = null;
                        try { config = view.ViewItemConfigurationString(i); } catch { }
                        if (!string.IsNullOrEmpty(config))
                        {
                            // prefer GUIDs that appear right after a "camera..." token, then the rest
                            foreach (System.Text.RegularExpressions.Match match in CameraGuidRegex.Matches(config))
                                if (Guid.TryParse(match.Groups[1].Value, out var id) && !candidates.Contains(id))
                                    candidates.Add(id);
                            foreach (System.Text.RegularExpressions.Match match in GuidRegex.Matches(config))
                                if (Guid.TryParse(match.Value, out var id) && !candidates.Contains(id))
                                    candidates.Add(id);
                        }
                        vm.ItemCandidates.Add(candidates);
                    }
                }
                catch (Exception ex)
                {
                    App.Log($"View '{view.Name}': {ex.Message}");
                }
                return vm;
            }

            var groupNode = new ViewModels.XpViewGroupViewModel { Name = item.Name };
            try
            {
                foreach (var child in item.GetChildren())
                {
                    var childNode = BuildXpNode(child, depth + 1);
                    if (childNode != null)
                        groupNode.Items.Add(childNode);
                }
            }
            catch (Exception ex)
            {
                App.Log($"View group '{item.Name}': {ex.Message}");
            }
            return groupNode.Items.Count > 0 ? groupNode : null;
        }

        private static readonly System.Text.RegularExpressions.Regex CameraGuidRegex =
            new System.Text.RegularExpressions.Regex(
                "(?i)camera[^0-9a-f]{0,40}([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})");

        private string SiteNameForServer(Guid serverId)
        {
            foreach (var site in Sites)
            {
                var found = FindSiteNameIn(site, serverId);
                if (found != null)
                    return found;
            }
            return "";
        }

        private static string FindSiteNameIn(SiteNodeViewModel node, Guid serverId)
        {
            if (node.Item != null && node.Item.FQID.ServerId.Id == serverId)
                return node.Name;
            foreach (var child in node.Children)
            {
                var found = FindSiteNameIn(child, serverId);
                if (found != null)
                    return found;
            }
            return null;
        }

        private static int CountXpViews(IEnumerable<object> nodes)
        {
            int count = 0;
            foreach (var node in nodes)
            {
                if (node is ViewModels.XpViewViewModel) count++;
                else if (node is ViewModels.XpViewGroupViewModel g) count += CountXpViews(g.Items);
            }
            return count;
        }

        /// <summary>
        /// Resolves an XProtect view's positions to camera Items: per position, the
        /// first candidate GUID that resolves as an accessible camera wins.
        /// </summary>
        public List<Item> ResolveXpViewCameras(ViewModels.XpViewViewModel view)
        {
            var result = new List<Item>();
            foreach (var candidates in view.ItemCandidates)
            {
                foreach (var id in candidates)
                {
                    Item item = null;
                    try { item = Configuration.Instance.GetItem(id, Kind.Camera); }
                    catch { }
                    if (item != null)
                    {
                        result.Add(item);
                        break;
                    }
                }
            }
            return result;
        }

        private static void CollectConnectedSites(IEnumerable<SiteNodeViewModel> nodes, List<(string, FQID)> result)
        {
            foreach (var node in nodes)
            {
                if (node.Item != null && node.Status == ViewModels.SiteStatus.Connected)
                    result.Add((node.Name, node.Item.FQID));
                CollectConnectedSites(node.Children, result);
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
