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
        public PermissionService Permissions { get; } = new PermissionService();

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
            // every saved site appears immediately as "(connecting...)" - logins run
            // sequentially and LoadSiteItem can block a long time on a dead address,
            // so without placeholders later sites look missing during startup
            var pending = Profiles.ToList()
                .Select(profile => (profile, placeholder: NewConnectingNode(profile)))
                .ToList();
            foreach (var entry in pending)
                Sites.Add(entry.placeholder);
            foreach (var entry in pending)
            {
                var node = await Connections.ConnectAsync(entry.profile);
                SwapInConnectedNode(entry.placeholder, node);
            }
        }

        public async Task<SiteNodeViewModel> AddSiteAsync(SiteProfile profile)
        {
            Profiles.Add(profile);
            ProfileStore.Save(Profiles);
            // show the attempt instantly - the SDK login below can block for a long
            // network timeout on a wrong address, and until it returns the site
            // would otherwise be in no list at all
            var placeholder = NewConnectingNode(profile);
            Sites.Add(placeholder);
            var node = await Connections.ConnectAsync(profile);
            SwapInConnectedNode(placeholder, node);
            return node;
        }

        private static SiteNodeViewModel NewConnectingNode(SiteProfile profile) =>
            new SiteNodeViewModel
            {
                Name = profile.Address,
                Profile = profile,
                Status = ViewModels.SiteStatus.Connecting
            };

        private void SwapInConnectedNode(SiteNodeViewModel placeholder, SiteNodeViewModel node)
        {
            int index = Sites.IndexOf(placeholder);
            if (index >= 0)
            {
                Sites[index] = node;
                OnSiteConnected(node);
            }
            else
            {
                // the user removed the site while it was still connecting - undo the login
                try { Connections.Disconnect(node); }
                catch (Exception ex) { App.Log("Disconnect abandoned site: " + ex.Message); }
            }
        }

        public void RemoveSite(SiteNodeViewModel node)
        {
            // must succeed even for sites that never connected (Item == null)
            try { StopMonitoringTree(node); } catch (Exception ex) { App.Log("RemoveSite monitoring: " + ex.Message); }
            try { Connections.Disconnect(node); } catch (Exception ex) { App.Log("RemoveSite disconnect: " + ex.Message); }
            Sites.Remove(node);
            if (node.Profile != null)
            {
                Profiles.Remove(node.Profile);
                ProfileStore.Save(Profiles);
            }
        }

        /// <summary>Drops and re-dials a site with its stored profile (fix-after-failure, credential refresh).</summary>
        public async Task ReconnectSiteAsync(SiteNodeViewModel node)
        {
            var profile = node.Profile;
            if (profile == null)
                return;
            try { StopMonitoringTree(node); } catch (Exception ex) { App.Log("Reconnect monitoring: " + ex.Message); }
            try { Connections.Disconnect(node); } catch (Exception ex) { App.Log("Reconnect disconnect: " + ex.Message); }
            int index = Sites.IndexOf(node);
            // keep the row visible (and its list position) as "(connecting...)" for the
            // whole re-dial instead of vanishing until the SDK login returns
            var placeholder = NewConnectingNode(profile);
            if (index >= 0)
                Sites[index] = placeholder;
            else
                Sites.Add(placeholder);
            var fresh = await Connections.ConnectAsync(profile);
            SwapInConnectedNode(placeholder, fresh);
        }

        /// <summary>Replaces a site's profile (edit dialog) and reconnects with the new settings.</summary>
        public async Task ReplaceSiteAsync(SiteNodeViewModel node, SiteProfile newProfile)
        {
            RemoveSite(node);
            await AddSiteAsync(newProfile);
        }

        private void OnSiteConnected(SiteNodeViewModel node)
        {
            if (node.Status == ViewModels.SiteStatus.Connected)
            {
                StartMonitoringTree(node);
                LoadPermissionsTree(node);
            }
            RefreshCameraTree();
            SiteConnected?.Invoke(node);
        }

        private void LoadPermissionsTree(SiteNodeViewModel node)
        {
            if (node.Item != null && node.Status != ViewModels.SiteStatus.Failed)
                Permissions.LoadSite(node.Item);
            foreach (var child in node.Children)
                LoadPermissionsTree(child);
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
            // identity is the full path, so "Lobby" can exist in two different groups
            var existing = ViewLayouts.FirstOrDefault(v =>
                v.DisplayPath.Equals(layout.DisplayPath, StringComparison.OrdinalIgnoreCase));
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

        /// <summary>Moves a view into a group (empty/null = ungrouped); a new group name
        /// simply creates that group. Remove+re-add so the grouped sidebar view regroups.</summary>
        public void MoveLayoutToGroup(ViewLayout layout, string group)
        {
            ViewLayouts.Remove(layout);
            layout.Group = string.IsNullOrWhiteSpace(group) ? null : group.Trim();
            SaveLayout(layout);
        }

        public void RenameLayout(ViewLayout layout, string newName)
        {
            if (string.IsNullOrWhiteSpace(newName))
                return;
            ViewLayouts.Remove(layout);
            layout.Name = newName.Trim();
            SaveLayout(layout);
        }

        /// <summary>Wipes every saved view (and with them every group); returns how many were removed.</summary>
        public int DeleteAllLayouts()
        {
            int count = ViewLayouts.Count;
            ViewLayouts.Clear();
            if (count > 0)
                _layoutStore.Save(ViewLayouts.ToList());
            return count;
        }

        /// <summary>Deletes every view in a group; returns how many were removed.</summary>
        public int DeleteLayoutGroup(string group)
        {
            var doomed = ViewLayouts.Where(v =>
                string.Equals(v.Group, group, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var layout in doomed)
                ViewLayouts.Remove(layout);
            if (doomed.Count > 0)
                _layoutStore.Save(ViewLayouts.ToList());
            return doomed.Count;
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
        /// Loads the XProtect views the logged-in user can see. Primary route:
        /// Configuration.GetViewGroups()/GetViewGroup(id) - the same server calls
        /// Smart Client makes, so the server applies the user's role permissions
        /// (Management Client pushes those to the view groups). Fallback for older
        /// servers / admin-only setups: the Config API ViewGroupFolder walk.
        /// Camera ids are extracted per view position as ordered candidate GUIDs;
        /// the first that resolves as a camera wins at load time, so schema
        /// differences between XProtect versions don't break us.
        /// </summary>
        private int _xpViewsLoading;

        public async System.Threading.Tasks.Task LoadXProtectViewsAsync()
        {
            var sites = new List<(string Name, FQID Fqid)>();
            CollectConnectedSites(Sites, sites);
            if (sites.Count == 0)
                return;
            // one sync at a time - re-triggers (expander clicks, the settle timer)
            // just leave the already-running task visible in the task center
            if (System.Threading.Interlocked.CompareExchange(ref _xpViewsLoading, 1, 0) != 0)
                return;
            var task = TaskCenter.Start("Sync XProtect views");
            try
            {
                var result = await System.Threading.Tasks.Task.Run(() =>
                {
                    var roots = LoadUserScopedViews(task, sites.Count > 0 ? sites[0].Name : "XProtect");
                    if (CountXpViews(roots) == 0)
                    {
                        App.Log("XProtect views: user-scoped fetch returned none, falling back to Config API walk");
                        roots = LoadConfigWalkViews(task, sites);
                    }
                    return roots;
                });
                XpViewTree.Clear();
                foreach (var root in result)
                    XpViewTree.Add(root);
                int viewCount = CountXpViews(result);
                task.Complete(viewCount > 0
                    ? $"{viewCount} view(s) found"
                    : "No views returned - check the role's Smart Client view rights, or re-expand to retry");
            }
            catch (Exception ex)
            {
                App.Log("XProtect views sync: " + ex);
                task.Fail(ex.Message);
            }
            finally
            {
                System.Threading.Interlocked.Exchange(ref _xpViewsLoading, 0);
            }
        }

        /// <summary>Permission-filtered view groups via the server command channel (what Smart Client uses).</summary>
        private List<object> LoadUserScopedViews(AppTask task, string siteName)
        {
            var roots = new List<object>();
            _xmlShapeLogs = 0;
            try
            {
                var groups = Configuration.Instance.GetViewGroups();
                App.Log($"XProtect views: server returned {groups.Count} user view group(s)");
                int done = 0;
                foreach (var info in groups)
                {
                    task.Update($"Reading view group '{info.Name}'...", done++ * 100.0 / groups.Count);
                    try
                    {
                        var group = Configuration.Instance.GetViewGroup(info.Id);
                        var xml = group?.ViewGroupData?.ViewGroupDataXml;
                        var node = new ViewModels.XpViewGroupViewModel { Name = info.Name };
                        if (xml != null)
                            ParseXpViewXml(xml, node, siteName, depth: 0);
                        if (node.Items.Count > 0)
                            roots.Add(node);
                        else
                            App.Log($"View group '{info.Name}': no views found in its XML");
                    }
                    catch (Exception ex)
                    {
                        App.Log($"View group '{info.Name}': {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                App.Log("User view groups: " + ex.Message);
            }
            return roots;
        }

        /// <summary>
        /// Walks Smart Client view-group XML. The schema shifts between XProtect
        /// versions, so this is deliberately loose: "View" elements become views,
        /// "ViewGroup"/"Group" elements become subgroups, anything else is a
        /// transparent container that is recursed through.
        /// </summary>
        private void ParseXpViewXml(System.Xml.XmlNode node, ViewModels.XpViewGroupViewModel target,
            string siteName, int depth)
        {
            if (depth > 14)
                return;
            foreach (System.Xml.XmlNode child in node.ChildNodes)
            {
                if (!(child is System.Xml.XmlElement element))
                    continue;
                if (element.LocalName.Equals("View", StringComparison.OrdinalIgnoreCase))
                {
                    var view = MakeXpView(element, siteName);
                    if (view != null)
                        target.Items.Add(view);
                }
                else if (element.LocalName.Equals("ViewGroup", StringComparison.OrdinalIgnoreCase) ||
                         element.LocalName.Equals("Group", StringComparison.OrdinalIgnoreCase))
                {
                    var name = XmlNameOf(element);
                    if (name == null && _xmlShapeLogs++ < 4)
                        App.Log("View XML: unnamed group " + XmlShapeOf(element));
                    var sub = new ViewModels.XpViewGroupViewModel { Name = name ?? "Group" };
                    ParseXpViewXml(element, sub, siteName, depth + 1);
                    if (sub.Items.Count > 0)
                        target.Items.Add(sub);
                }
                else
                {
                    ParseXpViewXml(element, target, siteName, depth + 1);
                }
            }
        }

        private int _xmlShapeLogs;

        private ViewModels.XpViewViewModel MakeXpView(System.Xml.XmlElement viewElement, string siteName)
        {
            var name = XmlNameOf(viewElement);
            if (name == null && _xmlShapeLogs++ < 4)
                App.Log("View XML: unnamed view " + XmlShapeOf(viewElement));
            var vm = new ViewModels.XpViewViewModel
            {
                Name = name ?? "View",
                SiteName = siteName
            };
            var itemElements = new List<System.Xml.XmlElement>();
            CollectViewItems(viewElement, itemElements, 0);
            // no recognizable per-position items: fall back to one blob of candidates
            var sources = itemElements.Count > 0
                ? itemElements.Select(e => e.OuterXml)
                : new[] { viewElement.OuterXml };
            foreach (var xml in sources)
            {
                var candidates = new List<Guid>();
                foreach (System.Text.RegularExpressions.Match match in CameraGuidRegex.Matches(xml))
                    if (Guid.TryParse(match.Groups[1].Value, out var id) && !candidates.Contains(id))
                        candidates.Add(id);
                foreach (System.Text.RegularExpressions.Match match in GuidRegex.Matches(xml))
                    if (Guid.TryParse(match.Value, out var id) && !candidates.Contains(id))
                        candidates.Add(id);
                if (candidates.Count > 0)
                    vm.ItemCandidates.Add(candidates);
            }
            return vm.ItemCandidates.Count > 0 ? vm : null;
        }

        private static void CollectViewItems(System.Xml.XmlElement element,
            List<System.Xml.XmlElement> result, int depth)
        {
            if (depth > 10)
                return;
            foreach (System.Xml.XmlNode child in element.ChildNodes)
            {
                if (!(child is System.Xml.XmlElement childElement))
                    continue;
                if (childElement.LocalName.Equals("ViewItem", StringComparison.OrdinalIgnoreCase))
                    result.Add(childElement);
                else
                    CollectViewItems(childElement, result, depth + 1);
            }
        }

        private static readonly string[] XmlNameKeys = { "DisplayName", "Name", "Title", "Caption" };

        /// <summary>Display name of a view/group element. Smart Client XML typically uses a
        /// DisplayName attribute, but attribute names and casing vary by version, so every
        /// name-ish attribute is tried case-insensitively before falling back to child elements.</summary>
        private static string XmlNameOf(System.Xml.XmlElement element)
        {
            foreach (var key in XmlNameKeys)
                foreach (System.Xml.XmlAttribute attribute in element.Attributes)
                    if (attribute.LocalName.Equals(key, StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(attribute.Value))
                        return attribute.Value.Trim();
            foreach (var key in XmlNameKeys)
                foreach (System.Xml.XmlNode child in element.ChildNodes)
                    if (child is System.Xml.XmlElement ce &&
                        ce.LocalName.Equals(key, StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(ce.InnerText))
                        return ce.InnerText.Trim();
            return null;
        }

        /// <summary>One-line schema fingerprint for app.log so naming issues are diagnosable
        /// from a real site without shipping the whole (potentially large) XML.</summary>
        private static string XmlShapeOf(System.Xml.XmlElement element)
        {
            var attrs = string.Join(",", element.Attributes.Cast<System.Xml.XmlAttribute>()
                .Select(a => a.LocalName).Take(8));
            var children = string.Join(",", element.ChildNodes.OfType<System.Xml.XmlElement>()
                .Select(c => c.LocalName).Distinct().Take(8));
            return $"<{element.LocalName} attrs=[{attrs}] children=[{children}]>";
        }

        /// <summary>Fallback: Config API ViewGroupFolder walk (needs configuration read access).</summary>
        private List<object> LoadConfigWalkViews(AppTask task, List<(string Name, FQID Fqid)> sites)
        {
            var roots = new List<object>();
            int done = 0;
            foreach (var (name, fqid) in sites)
            {
                task.Update($"Reading views on {name}...", done++ * 100.0 / sites.Count);
                try
                {
                    var management = new VideoOS.Platform.ConfigurationItems.ManagementServer(fqid);
                    var siteGroup = new ViewModels.XpViewGroupViewModel { Name = name };
                    foreach (VideoOS.Platform.ConfigurationItems.ViewGroup group in
                             management.ViewGroupFolder.ViewGroups)
                        AddXpGroup(siteGroup.Items, group, name, depth: 0);
                    if (siteGroup.Items.Count > 0)
                        roots.Add(siteGroup);
                }
                catch (Exception ex)
                {
                    App.Log($"XProtect views for {name}: {ex.Message}");
                }
            }
            return roots;
        }

        private void AddXpGroup(ObservableCollection<object> target,
            VideoOS.Platform.ConfigurationItems.ViewGroup group, string siteName, int depth)
        {
            if (depth > 8)
                return;
            var node = new ViewModels.XpViewGroupViewModel { Name = group.Name };
            try
            {
                foreach (VideoOS.Platform.ConfigurationItems.View view in group.ViewFolder.Views)
                {
                    var vm = new ViewModels.XpViewViewModel { Name = view.Name, SiteName = siteName };
                    try
                    {
                        foreach (var viewItem in view.ViewItemChildItems
                                     .OrderBy(v => v.ViewItemPosition))
                        {
                            var xml = viewItem.ViewItemDefinitionXml ?? "";
                            var candidates = new List<Guid>();
                            // camera-context GUIDs first, then every other GUID as fallback;
                            // the view item's own id never resolves as a camera so it's harmless
                            foreach (System.Text.RegularExpressions.Match match in CameraGuidRegex.Matches(xml))
                                if (Guid.TryParse(match.Groups[1].Value, out var id) && !candidates.Contains(id))
                                    candidates.Add(id);
                            foreach (System.Text.RegularExpressions.Match match in GuidRegex.Matches(xml))
                                if (Guid.TryParse(match.Value, out var id) && !candidates.Contains(id))
                                    candidates.Add(id);
                            if (candidates.Count > 0)
                                vm.ItemCandidates.Add(candidates);
                        }
                    }
                    catch (Exception ex)
                    {
                        App.Log($"View '{view.Name}' items: {ex.Message}");
                    }
                    node.Items.Add(vm);
                }
                foreach (VideoOS.Platform.ConfigurationItems.ViewGroup child in
                         group.ViewGroupFolder.ViewGroups)
                    AddXpGroup(node.Items, child, siteName, depth + 1);
            }
            catch (Exception ex)
            {
                App.Log($"View group '{group.Name}': {ex.Message}");
            }
            if (node.Items.Count > 0)
                target.Add(node);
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

        /// <summary>All XProtect views flattened with their group path ("Group / Sub / View"),
        /// for flat pickers like the wall-window combo.</summary>
        public List<(string Path, ViewModels.XpViewViewModel View)> FlattenXpViews()
        {
            var result = new List<(string, ViewModels.XpViewViewModel)>();
            FlattenXpViews(XpViewTree, "", result);
            return result;
        }

        private static void FlattenXpViews(System.Collections.IEnumerable nodes, string prefix,
            List<(string, ViewModels.XpViewViewModel)> result)
        {
            foreach (var node in nodes)
            {
                if (node is ViewModels.XpViewViewModel view)
                    result.Add((prefix + view.Name, view));
                else if (node is ViewModels.XpViewGroupViewModel group)
                    FlattenXpViews(group.Items, prefix + group.Name + " / ", result);
            }
        }

        /// <summary>
        /// Imports an XProtect view as a local MIRENZU view (persisted per Windows
        /// account in layouts.json), so it works offline from the server-side view
        /// store - on wall windows, in the palette, and across launches. A local
        /// view with the same name is replaced.
        /// </summary>
        public ViewLayout ImportXpView(ViewModels.XpViewViewModel view, string groupPath = null)
        {
            var cameras = ResolveXpViewCameras(view);
            if (cameras.Count == 0)
                return null;
            if (groupPath == null)
            {
                // derive the group path from the tree ("Group / Sub / View" minus the view name)
                var flat = FlattenXpViews().FirstOrDefault(v => v.View == view);
                if (flat.View != null && flat.Path.Length > view.Name.Length)
                    groupPath = flat.Path.Substring(0, flat.Path.Length - view.Name.Length).TrimEnd(' ', '/');
            }
            int cols = (int)Math.Ceiling(Math.Sqrt(cameras.Count));
            int rows = (int)Math.Ceiling(cameras.Count / (double)cols);
            var layout = new ViewLayout { Name = view.Name, Group = groupPath, Rows = rows, Cols = cols };
            for (int i = 0; i < cameras.Count; i++)
            {
                layout.Panes.Add(new PaneDef
                {
                    Row = i / cols,
                    Col = i % cols,
                    Cameras = new List<CameraRef>
                    {
                        new CameraRef { Id = cameras[i].FQID.ObjectId, Name = cameras[i].Name }
                    }
                });
            }
            SaveLayout(layout);
            return layout;
        }

        /// <summary>Imports every view under an XProtect view group, keeping the group
        /// structure as local view folders; returns how many succeeded.</summary>
        public int ImportXpGroup(ViewModels.XpViewGroupViewModel group, string parentPath = null)
        {
            string path = string.IsNullOrEmpty(parentPath) ? group.Name : parentPath + " / " + group.Name;
            int imported = 0;
            foreach (var node in group.Items)
            {
                if (node is ViewModels.XpViewViewModel view)
                    imported += ImportXpView(view, path) != null ? 1 : 0;
                else if (node is ViewModels.XpViewGroupViewModel sub)
                    imported += ImportXpGroup(sub, path);
            }
            return imported;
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

        /// <summary>Settings-triggered re-sync of the camera tree (Live sidebar, pickers,
        /// Tweak), tracked in the task center. Must run on the UI thread - it mutates
        /// the bound site tree.</summary>
        public void RefreshCameraTreeTracked()
        {
            var task = TaskCenter.Start("Refresh camera tree");
            try
            {
                RefreshCameraTree();
                task.Complete("Camera tree refreshed");
            }
            catch (Exception ex)
            {
                App.Log("Camera tree refresh: " + ex.Message);
                task.Fail(ex.Message);
            }
        }

        /// <summary>Settings-triggered rebuild of the monitoring item caches plus a fresh
        /// state snapshot request per site, tracked in the task center.</summary>
        public void RefreshMonitoringTracked()
        {
            var task = TaskCenter.Start("Refresh monitoring");
            try
            {
                Monitoring.RefreshAllCaches();
                task.Complete("Caches rebuilt, state snapshots requested");
            }
            catch (Exception ex)
            {
                App.Log("Monitoring refresh: " + ex.Message);
                task.Fail(ex.Message);
            }
        }

        /// <summary>Raised when an admin flips the station watermark policy
        /// (Tweak > Administration > Viewing station).</summary>
        public event Action WatermarkPolicyChanged;

        public void SetPlaybackWatermark(bool on)
        {
            if (Settings.PlaybackWatermark == on)
                return;
            Settings.PlaybackWatermark = on;
            SaveSettings();
            WatermarkPolicyChanged?.Invoke();
        }

        public void Shutdown()
        {
            Monitoring?.Shutdown();
            Playback.Shutdown();
        }
    }
}
