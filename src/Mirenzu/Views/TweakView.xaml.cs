using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Mirenzu.Services;
using VideoOS.Platform;
using VideoOS.Platform.ConfigurationItems;

namespace Mirenzu.Views
{
    public class TweakSite
    {
        public string Name { get; set; }
        public FQID Fqid { get; set; }
        /// <summary>Full physical tree (recorder -> cameras); source data, never filtered.</summary>
        public ObservableCollection<TweakRecorder> Recorders { get; } = new ObservableCollection<TweakRecorder>();
        /// <summary>Server-side camera groups (device groups), members mapped to the same TweakCamera objects.</summary>
        public List<TweakGroup> Groups { get; } = new List<TweakGroup>();
        /// <summary>What the tree actually shows: recorders or groups, after the name filter.</summary>
        public ObservableCollection<object> Items { get; } = new ObservableCollection<object>();
    }

    /// <summary>A Milestone camera (device) group in the Tweak tree; may nest.</summary>
    public class TweakGroup
    {
        public string Name { get; set; }
        public ObservableCollection<object> Items { get; } = new ObservableCollection<object>();

        public List<TweakCamera> CollectCameras()
        {
            var result = new List<TweakCamera>();
            Collect(this, result);
            return result;
        }

        private static void Collect(TweakGroup group, List<TweakCamera> result)
        {
            foreach (var item in group.Items)
            {
                if (item is TweakCamera camera && !result.Contains(camera))
                    result.Add(camera);
                else if (item is TweakGroup sub)
                    Collect(sub, result);
            }
        }
    }

    /// <summary>Row of the stream-usage editor; maps display names to raw values on save.</summary>
    public class StreamUsageRow
    {
        public StreamUsageChildItem Child { get; set; }
        public List<string> StreamNames { get; set; }
        public string StreamName { get; set; }
        public List<string> LiveModes { get; set; }
        public string LiveMode { get; set; }
        public bool LiveDefault { get; set; }
        public bool Record { get; set; }
        public bool DefaultPlayback { get; set; }
        public bool UseEdge { get; set; }
    }

    public class ModelGroup
    {
        public string Model { get; set; }
        public TweakSite Site { get; set; }
        public List<TweakCamera> Cameras { get; set; }
        public string Subtitle => $"{Cameras.Count} camera(s) on {Site.Name}";
    }

    public class TweakRecorder
    {
        public string Name { get; set; }
        public ObservableCollection<TweakCamera> Cameras { get; } = new ObservableCollection<TweakCamera>();
    }

    public class TweakCamera
    {
        public string Name { get; set; }
        public string HardwareName { get; set; }
        public string SiteName { get; set; }
        public Guid Id { get; set; }
        public Camera Config { get; set; }
        public Hardware HardwareConfig { get; set; }
    }

    public class InfoRow
    {
        public string Key { get; set; }
        public string Value { get; set; }
    }

    public class PropRow
    {
        public string FullKey { get; set; }
        public string DisplayKey { get; set; }
        public string Value { get; set; }
        public string Original { get; set; }
    }

    public class StreamGroup
    {
        public string Title { get; set; }
        public List<PropRow> Rows { get; set; } = new List<PropRow>();
    }

    /// <summary>
    /// Tweak tab: recorders and cameras per site (Configuration API typed walk),
    /// with an editor for a camera's general + recording settings. Saves go to the
    /// site's management server; validation and permission errors surface inline.
    /// </summary>
    public partial class TweakView : UserControl
    {
        private Workspace _workspace;
        private readonly ObservableCollection<TweakSite> _sites = new ObservableCollection<TweakSite>();
        private TweakCamera _current;
        private bool _loaded;
        private bool _loading;
        private Guid _pendingFocus;

        public TweakView()
        {
            InitializeComponent();
            _tree.ItemsSource = _sites;
        }

        public void Initialize(Workspace workspace)
        {
            _workspace = workspace;
            _adminView.Initialize(workspace);
        }

        public void OnShown()
        {
            if (_tabAdmin.IsChecked == true)
            {
                _adminView.OnShown();
                return;
            }
            if (!_loaded && !_loading)
                _ = LoadAsync();
            else if (_current != null)
                StartPreview(_current); // resume the preview stopped when the tab was hidden
        }

        /// <summary>Switches between the camera editor and the Administration panel.</summary>
        private void SectionTabClicked(object sender, RoutedEventArgs e)
        {
            bool admin = ReferenceEquals(sender, _tabAdmin) && _tabAdmin.IsChecked == true;
            _tabAdmin.IsChecked = admin;
            _tabCameras.IsChecked = !admin;
            _camerasPanel.Visibility = admin ? Visibility.Collapsed : Visibility.Visible;
            _adminView.Visibility = admin ? Visibility.Visible : Visibility.Collapsed;
            if (admin)
            {
                StopPreview(); // no live stream while the camera editor is hidden
                _adminView.OnShown();
            }
            else
            {
                OnShown();
            }
        }

        /// <summary>Jump straight to a camera's editor (e.g. from the Monitor tab).</summary>
        public void FocusCamera(Guid cameraId)
        {
            if (_tabAdmin.IsChecked == true)
            {
                _tabAdmin.IsChecked = false;
                _tabCameras.IsChecked = true;
                _camerasPanel.Visibility = Visibility.Visible;
                _adminView.Visibility = Visibility.Collapsed;
            }
            var cam = _sites.SelectMany(s => s.Recorders).SelectMany(r => r.Cameras)
                            .FirstOrDefault(c => c.Id == cameraId);
            if (cam != null)
                LoadEditor(cam);
            else
                _pendingFocus = cameraId; // applied after the tree loads
        }

        private void RefreshClicked(object sender, RoutedEventArgs e)
        {
            if (!_loading)
                _ = LoadAsync();
        }

        private async Task LoadAsync()
        {
            _loading = true;
            _loadStatus.Text = "Loading recorders and cameras...";
            var siteNodes = new List<(string Name, FQID Fqid)>();
            CollectSites(_workspace.Sites, siteNodes);
            var task = _workspace.TaskCenter.Start("Tweak: load recorders & cameras");

            var result = await Task.Run(() =>
            {
                var sites = new List<TweakSite>();
                int done = 0;
                foreach (var (name, fqid) in siteNodes)
                {
                    task.Update($"Reading {name}...", siteNodes.Count == 0 ? -1 : done++ * 100.0 / siteNodes.Count);
                    var site = new TweakSite { Name = name, Fqid = fqid };
                    var camerasById = new Dictionary<Guid, TweakCamera>();
                    try
                    {
                        var management = new ManagementServer(fqid);
                        foreach (RecordingServer recorder in management.RecordingServerFolder.RecordingServers)
                        {
                            var rec = new TweakRecorder { Name = recorder.Name };
                            foreach (Hardware hardware in recorder.HardwareFolder.Hardwares)
                            {
                                foreach (Camera camera in hardware.CameraFolder.Cameras)
                                {
                                    Guid.TryParse(camera.Id, out var id);
                                    var cam = new TweakCamera
                                    {
                                        Name = camera.Name,
                                        HardwareName = hardware.Name,
                                        SiteName = name,
                                        Id = id,
                                        Config = camera,
                                        HardwareConfig = hardware
                                    };
                                    rec.Cameras.Add(cam);
                                    if (id != Guid.Empty && !camerasById.ContainsKey(id))
                                        camerasById[id] = cam;
                                }
                            }
                            if (rec.Cameras.Count > 0)
                                site.Recorders.Add(rec);
                        }
                        // premade device groups, mapped onto the same camera objects
                        try
                        {
                            AddCameraGroups(management.CameraGroupFolder, site.Groups, camerasById, depth: 0);
                        }
                        catch (Exception ex)
                        {
                            App.Log($"Tweak camera groups for {name}: {ex.Message}");
                        }
                    }
                    catch (Exception ex)
                    {
                        App.Log($"Tweak load for {name}: {ex.Message}");
                        site.Recorders.Add(new TweakRecorder { Name = "(unavailable: " + Shorten(ex.Message) + ")" });
                    }
                    sites.Add(site);
                }
                return sites;
            });

            _sites.Clear();
            foreach (var site in result)
                _sites.Add(site);
            RebuildTreeItems();
            int cameraCount = result.Sum(s => s.Recorders.Sum(r => r.Cameras.Count));
            _loadStatus.Text = $"{result.Count} site(s), {cameraCount} camera(s). Select a camera to edit.";
            task.Complete($"{result.Count} site(s), {cameraCount} camera(s)");
            _loading = false;
            _loaded = true;

            if (_pendingFocus != Guid.Empty)
            {
                var pending = _pendingFocus;
                _pendingFocus = Guid.Empty;
                FocusCamera(pending);
            }
        }

        /// <summary>Recursively reads server-side device groups; members resolve against the
        /// physical walk's TweakCamera objects so both tree modes edit the same instances.</summary>
        private static void AddCameraGroups(CameraGroupFolder folder, ICollection<TweakGroup> target,
            Dictionary<Guid, TweakCamera> camerasById, int depth)
        {
            if (depth > 6)
                return;
            foreach (CameraGroup group in folder.CameraGroups)
            {
                var node = new TweakGroup { Name = group.Name };
                try
                {
                    var subGroups = new List<TweakGroup>();
                    AddCameraGroups(group.CameraGroupFolder, subGroups, camerasById, depth + 1);
                    foreach (var sub in subGroups)
                        node.Items.Add(sub);
                    foreach (Camera member in group.CameraFolder.Cameras)
                        if (Guid.TryParse(member.Id, out var id) && camerasById.TryGetValue(id, out var cam))
                            node.Items.Add(cam);
                }
                catch (Exception ex)
                {
                    App.Log($"Camera group '{group.Name}': {ex.Message}");
                }
                target.Add(node); // empty groups stay visible - they exist on the server
            }
        }

        #region Tree modes + filter

        /// <summary>Rebuilds each site's visible tree from the view-by mode and name filter.</summary>
        private void RebuildTreeItems()
        {
            bool byGroups = _viewByCombo.SelectedIndex == 1;
            string filter = (_filterBox.Text ?? "").Trim();
            foreach (var site in _sites)
            {
                site.Items.Clear();
                if (byGroups)
                {
                    foreach (var group in site.Groups)
                    {
                        var filtered = FilterGroup(group, filter);
                        if (filtered != null)
                            site.Items.Add(filtered);
                    }
                    if (site.Groups.Count == 0)
                        site.Items.Add(new TweakGroup { Name = "(no camera groups on this site)" });
                }
                else
                {
                    foreach (var recorder in site.Recorders)
                    {
                        if (filter.Length == 0)
                        {
                            site.Items.Add(recorder);
                            continue;
                        }
                        var copy = new TweakRecorder { Name = recorder.Name };
                        foreach (var cam in recorder.Cameras.Where(c => MatchesFilter(c, filter)))
                            copy.Cameras.Add(cam);
                        if (copy.Cameras.Count > 0)
                            site.Items.Add(copy);
                    }
                }
            }
        }

        private static bool MatchesFilter(TweakCamera camera, string filter) =>
            filter.Length == 0 ||
            camera.Name?.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0 ||
            camera.HardwareName?.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>Copy of a group containing only matches; null when filtering removed everything.</summary>
        private static TweakGroup FilterGroup(TweakGroup group, string filter)
        {
            if (filter.Length == 0)
                return group;
            var copy = new TweakGroup { Name = group.Name };
            foreach (var item in group.Items)
            {
                if (item is TweakGroup sub)
                {
                    var filtered = FilterGroup(sub, filter);
                    if (filtered != null)
                        copy.Items.Add(filtered);
                }
                else if (item is TweakCamera cam && MatchesFilter(cam, filter))
                {
                    copy.Items.Add(cam);
                }
            }
            return copy.Items.Count > 0 ? copy : null;
        }

        private void ViewByChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_sites.Count > 0)
                RebuildTreeItems();
        }

        private void FilterChanged(object sender, TextChangedEventArgs e)
        {
            if (_sites.Count > 0)
                RebuildTreeItems();
        }

        #endregion

        private static void CollectSites(IEnumerable<ViewModels.SiteNodeViewModel> nodes, List<(string, FQID)> result)
        {
            foreach (var node in nodes)
            {
                if (node.Item != null && node.Status != ViewModels.SiteStatus.Failed)
                    result.Add((node.Name, node.Item.FQID));
                CollectSites(node.Children, result);
            }
        }

        #region Editor

        private void TreeSelectionChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (e.NewValue is TweakCamera cam)
                LoadEditor(cam);
            else if (e.NewValue is TweakSite site)
                ShowBulkPanel(site, site.Name + " - bulk by model",
                    site.Recorders.SelectMany(r => r.Cameras).ToList());
            else if (e.NewValue is TweakGroup group)
            {
                var cameras = group.CollectCameras();
                // owner by member site name: robust even for filtered tree copies
                var owner = _sites.FirstOrDefault(s => s.Name == cameras.FirstOrDefault()?.SiteName)
                            ?? _sites.FirstOrDefault();
                if (owner != null && cameras.Count > 0)
                    ShowBulkPanel(owner, $"Group '{group.Name}' - bulk by model", cameras);
            }
        }

        #region Bulk by model

        private void ShowBulkPanel(TweakSite site, string title, List<TweakCamera> cameras)
        {
            StopPreview();
            _editor.Visibility = Visibility.Collapsed;
            _editorPlaceholder.Visibility = Visibility.Collapsed;
            _bulkPanel.Visibility = Visibility.Visible;
            _bulkTitle.Text = title;
            _bulkStatus.Text = "";
            _modelList.ItemsSource = cameras
                .Distinct()
                .GroupBy(c => string.IsNullOrWhiteSpace(c.HardwareConfig?.Model) ? "(unknown model)" : c.HardwareConfig.Model)
                .OrderByDescending(g => g.Count())
                .Select(g => new ModelGroup { Model = g.Key, Site = site, Cameras = g.ToList() })
                .ToList();
        }

        private async void CreateModelGroupClicked(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.Tag is ModelGroup group))
                return;
            _bulkStatus.Text = $"Creating camera group '{group.Model}'...";
            _bulkStatus.Foreground = (Brush)FindResource("TextDimBrush");
            var task = _workspace.TaskCenter.Start($"Create group '{group.Model}'", "Creating group on the site...");
            string error = null;
            int added = 0;
            await Task.Run(() =>
            {
                try
                {
                    var management = new ManagementServer(group.Site.Fqid);
                    var folder = management.CameraGroupFolder;
                    CameraGroup target = null;
                    foreach (CameraGroup existing in folder.CameraGroups)
                        if (existing.Name == group.Model) { target = existing; break; }
                    if (target == null)
                    {
                        var task = folder.AddDeviceGroup(group.Model, "Created by MIRENZU (grouped by device model)");
                        for (int i = 0; i < 10 && string.IsNullOrEmpty(task.Path); i++)
                        {
                            System.Threading.Thread.Sleep(300);
                            task.UpdateState();
                        }
                        if (string.IsNullOrEmpty(task.Path))
                            throw new Exception(string.IsNullOrEmpty(task.ErrorText) ? "group creation did not return a path" : task.ErrorText);
                        target = new CameraGroup(group.Site.Fqid.ServerId, task.Path);
                    }
                    int index = 0;
                    foreach (var cam in group.Cameras)
                    {
                        task.Update($"Adding {cam.Name} ({++index}/{group.Cameras.Count})",
                            index * 100.0 / group.Cameras.Count);
                        try
                        {
                            target.CameraFolder.AddDeviceGroupMember(cam.Config.Path);
                            added++;
                        }
                        catch (Exception ex)
                        {
                            // already a member is fine; log everything else
                            App.Log($"Group member {cam.Name}: {ex.Message}");
                        }
                    }
                }
                catch (VideoOS.Platform.NotAuthorizedMIPException)
                {
                    error = "Your account does not have configuration rights on this site.";
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                }
            });
            if (error == null)
            {
                _bulkStatus.Text = $"Camera group '{group.Model}' ready - {added} camera(s) added (already-present members are skipped).";
                _bulkStatus.Foreground = (Brush)FindResource("GreenBrush");
                task.Complete($"{added} camera(s) in group");
            }
            else
            {
                _bulkStatus.Text = "Group creation failed: " + error;
                _bulkStatus.Foreground = (Brush)FindResource("RedBrush");
                task.Fail(error);
            }
        }

        private async void BulkApplyClicked(object sender, RoutedEventArgs e)
        {
            if (!((sender as FrameworkElement)?.Tag is ModelGroup group))
                return;
            var dialog = new Mirenzu.Windows.BulkApplyWindow(group)
            { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() != true)
                return;

            _bulkStatus.Text = $"Applying settings to {group.Cameras.Count} camera(s)...";
            _bulkStatus.Foreground = (Brush)FindResource("TextDimBrush");
            var task = _workspace.TaskCenter.Start($"Bulk settings: {group.Model}");
            int ok = 0;
            var errors = new List<string>();
            await Task.Run(() =>
            {
                int index = 0;
                foreach (var cam in group.Cameras)
                {
                    task.Update($"{cam.Name} ({++index}/{group.Cameras.Count})",
                        index * 100.0 / group.Cameras.Count);
                    try
                    {
                        BulkApplyToCamera(cam.Config, dialog);
                        ok++;
                    }
                    catch (Exception ex)
                    {
                        errors.Add($"{cam.Name}: {ex.Message}");
                        App.Log($"Bulk apply {cam.Name}: {ex.Message}");
                    }
                }
            });
            if (errors.Count == 0)
            {
                _bulkStatus.Text = $"Applied to all {ok} camera(s).";
                _bulkStatus.Foreground = (Brush)FindResource("GreenBrush");
                task.Complete($"Applied to {ok} camera(s)");
            }
            else
            {
                _bulkStatus.Text = $"Applied to {ok} camera(s); {errors.Count} failed. First error: {errors[0]}";
                _bulkStatus.Foreground = (Brush)FindResource("AmberBrush");
                task.Fail($"{ok} ok, {errors.Count} failed: {errors[0]}");
            }
        }

        /// <summary>Pushes every section of the bulk dialog (general, recording, driver
        /// stream settings, stream usage) onto one camera. Throws on the first failure
        /// so the caller can report it per camera.</summary>
        private static void BulkApplyToCamera(Camera c, Mirenzu.Windows.BulkApplyWindow dialog)
        {
            bool typedTouched = false;
            if (dialog.CameraEnabled.HasValue) { c.Enabled = dialog.CameraEnabled.Value; typedTouched = true; }
            if (dialog.RecordingEnabled.HasValue) { c.RecordingEnabled = dialog.RecordingEnabled.Value; typedTouched = true; }
            if (dialog.Framerate.HasValue) { c.RecordingFramerate = dialog.Framerate.Value; typedTouched = true; }
            if (dialog.KeyframesOnly.HasValue) { c.RecordKeyframesOnly = dialog.KeyframesOnly.Value; typedTouched = true; }
            if (dialog.PrebufferSeconds.HasValue)
            {
                c.PrebufferEnabled = dialog.PrebufferSeconds.Value > 0;
                if (dialog.PrebufferSeconds.Value > 0)
                    c.PrebufferSeconds = dialog.PrebufferSeconds.Value;
                typedTouched = true;
            }
            if (dialog.ManualTimeout.HasValue) { c.ManualRecordingTimeoutEnabled = dialog.ManualTimeout.Value; typedTouched = true; }
            if (dialog.ManualTimeoutMinutes.HasValue) { c.ManualRecordingTimeoutMinutes = dialog.ManualTimeoutMinutes.Value; typedTouched = true; }
            if (dialog.EdgeStorage.HasValue) { c.EdgeStorageEnabled = dialog.EdgeStorage.Value; typedTouched = true; }
            if (typedTouched)
                c.Save();

            // driver stream settings: rows are matched per stream index by display key,
            // because the raw keys embed each camera's own stream GUID
            if (dialog.StreamChanges.Count > 0)
            {
                DeviceDriverSettings settings = null;
                foreach (DeviceDriverSettings s in c.DeviceDriverSettingsFolder.DeviceDriverSettings) { settings = s; break; }
                if (settings != null)
                {
                    bool touched = false;
                    int index = 0;
                    foreach (StreamChildItem stream in settings.StreamChildItems)
                    {
                        foreach (var change in dialog.StreamChanges)
                        {
                            if (change.StreamIndex != index)
                                continue;
                            string key = stream.Properties.KeysFullName
                                .FirstOrDefault(k => DisplayKeyOf(k) == change.DisplayKey);
                            if (key != null)
                            {
                                stream.Properties.SetValue(key, change.Value);
                                touched = true;
                            }
                        }
                        index++;
                    }
                    if (touched)
                        settings.Save();
                }
            }

            // stream usage: applied by row index; stream/live-mode names resolve through
            // each camera's own display->raw dictionaries (same-model cameras share them)
            if (dialog.UsageApplies.Count > 0)
            {
                StreamDefinition definition = null;
                foreach (StreamDefinition d in c.StreamFolder.Streams) { definition = d; break; }
                if (definition != null)
                {
                    var children = new List<StreamUsageChildItem>();
                    foreach (StreamUsageChildItem child in definition.StreamUsageChildItems)
                        children.Add(child);
                    bool touched = false;
                    foreach (var apply in dialog.UsageApplies)
                    {
                        if (apply.Index < 0 || apply.Index >= children.Count)
                            continue;
                        var child = children[apply.Index];
                        var streamValues = child.StreamReferenceIdValues ?? new Dictionary<string, string>();
                        if (apply.StreamName != null && streamValues.TryGetValue(apply.StreamName, out var streamId))
                            child.StreamReferenceId = streamId;
                        var liveValues = child.LiveModeValues ?? new Dictionary<string, string>();
                        if (apply.LiveMode != null && liveValues.TryGetValue(apply.LiveMode, out var liveMode))
                            child.LiveMode = liveMode;
                        child.LiveDefault = apply.LiveDefault;
                        child.Record = apply.Record;
                        child.DefaultPlayback = apply.DefaultPlayback;
                        child.UseEdge = apply.UseEdge;
                        touched = true;
                    }
                    if (touched)
                        definition.Save();
                }
            }
        }

        #endregion

        private void LoadEditor(TweakCamera cam)
        {
            _current = cam;
            _editorPlaceholder.Visibility = Visibility.Collapsed;
            _bulkPanel.Visibility = Visibility.Collapsed;
            _editor.Visibility = Visibility.Visible;
            _editorTitle.Text = cam.Name;
            _editorSubtitle.Text = $"{cam.SiteName}  ·  {cam.HardwareName}";
            _saveStatus.Text = "";
            _streamStatus.Text = "";
            StartPreview(cam);
            _ = LoadDeviceDetailsAsync(cam);
            try
            {
                var c = cam.Config;
                _fEnabled.IsChecked = c.Enabled;
                _fName.Text = c.Name;
                _fDescription.Text = c.Description;
                _fRecEnabled.IsChecked = c.RecordingEnabled;
                _fFramerate.Text = c.RecordingFramerate.ToString(CultureInfo.InvariantCulture);
                _fKeyframes.IsChecked = c.RecordKeyframesOnly;
                _fPrebuffer.IsChecked = c.PrebufferEnabled;
                _fPrebufferSeconds.Text = c.PrebufferSeconds.ToString(CultureInfo.InvariantCulture);
                _fManualTimeout.IsChecked = c.ManualRecordingTimeoutEnabled;
                _fManualTimeoutMinutes.Text = c.ManualRecordingTimeoutMinutes.ToString(CultureInfo.InvariantCulture);
                _fEdge.IsChecked = c.EdgeStorageEnabled;
            }
            catch (Exception ex)
            {
                ShowStatus("Could not read settings: " + ex.Message, error: true);
            }
        }

        private void RevertClicked(object sender, RoutedEventArgs e)
        {
            if (_current != null)
                LoadEditor(_current);
        }

        private async void SaveClicked(object sender, RoutedEventArgs e)
        {
            var cam = _current;
            if (cam == null)
                return;
            if (!double.TryParse(_fFramerate.Text, NumberStyles.Any, CultureInfo.InvariantCulture, out var framerate) ||
                !int.TryParse(_fPrebufferSeconds.Text, out var prebufferSeconds) ||
                !int.TryParse(_fManualTimeoutMinutes.Text, out var timeoutMinutes))
            {
                ShowStatus("Framerate, pre-buffer seconds and timeout minutes must be numbers.", error: true);
                return;
            }

            bool enabled = _fEnabled.IsChecked == true;
            string name = _fName.Text.Trim();
            string description = _fDescription.Text;
            bool recEnabled = _fRecEnabled.IsChecked == true;
            bool keyframes = _fKeyframes.IsChecked == true;
            bool prebuffer = _fPrebuffer.IsChecked == true;
            bool manualTimeout = _fManualTimeout.IsChecked == true;
            bool edge = _fEdge.IsChecked == true;

            _saveButton.IsEnabled = false;
            ShowStatus("Saving...", error: false);
            string error = null;
            await Task.Run(() =>
            {
                try
                {
                    var c = cam.Config;
                    c.Enabled = enabled;
                    if (!string.IsNullOrWhiteSpace(name))
                        c.Name = name;
                    c.Description = description;
                    c.RecordingEnabled = recEnabled;
                    c.RecordingFramerate = framerate;
                    c.RecordKeyframesOnly = keyframes;
                    c.PrebufferEnabled = prebuffer;
                    c.PrebufferSeconds = prebufferSeconds;
                    c.ManualRecordingTimeoutEnabled = manualTimeout;
                    c.ManualRecordingTimeoutMinutes = timeoutMinutes;
                    c.EdgeStorageEnabled = edge;
                    c.Save();
                }
                catch (VideoOS.Platform.Proxy.ConfigApi.ValidateResultException vex)
                {
                    var first = vex.ValidateResult?.ErrorResults?.FirstOrDefault();
                    error = first != null
                        ? $"Rejected by server: {first.ErrorText} (field: {first.ErrorProperty})"
                        : "Rejected by server: " + vex.Message;
                }
                catch (VideoOS.Platform.NotAuthorizedMIPException)
                {
                    error = "Your account does not have configuration rights on this site.";
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                }
            });

            _saveButton.IsEnabled = true;
            if (error == null)
            {
                cam.Name = name;
                _editorTitle.Text = name;
                ShowStatus("Saved. Changes take effect on the recording server shortly.", error: false, success: true);
            }
            else
            {
                App.Log($"Tweak save {cam.Name}: {error}");
                ShowStatus(error, error: true);
            }
        }

        #region Live preview

        private VideoOS.Platform.Client.ImageViewerWpfControl _preview;
        private bool _previewConnected;

        private void StartPreview(TweakCamera cam)
        {
            StopPreview();
            try
            {
                var item = Configuration.Instance.GetItem(cam.Id, Kind.Camera);
                if (item == null)
                {
                    _previewStatus.Text = "No live preview available (site not connected)";
                    _previewStatus.Visibility = Visibility.Visible;
                    return;
                }
                if (_preview == null)
                {
                    _preview = new VideoOS.Platform.Client.ImageViewerWpfControl();
                    _previewHost.Children.Add(_preview);
                }
                _preview.CameraFQID = item.FQID;
                _preview.EnableVisibleHeader = false;
                _preview.StreamId = Guid.Empty;
                _preview.AdaptiveStreaming = true; // preview pane is small - let the server pick
                _preview.Initialize();
                _preview.Connect();
                _previewConnected = true;
                _previewStatus.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                App.Log("Tweak preview: " + ex.Message);
                _previewStatus.Text = "Preview failed: " + ex.Message;
                _previewStatus.Visibility = Visibility.Visible;
            }
        }

        private void StopPreview()
        {
            if (_preview != null && _previewConnected)
            {
                try { _preview.Disconnect(); }
                catch (Exception ex) { App.Log("Tweak preview disconnect: " + ex.Message); }
                _previewConnected = false;
            }
        }

        /// <summary>Called by the shell when the Tweak tab is hidden - stop the preview stream.</summary>
        public void OnHidden()
        {
            StopPreview();
        }

        #endregion

        #region Device details (hardware info + stream driver settings)

        private DeviceDriverSettings _currentDriverSettings;
        private List<StreamGroup> _streamGroupsData = new List<StreamGroup>();
        private StreamDefinition _currentStreamDefinition;
        private List<StreamUsageRow> _usageRows = new List<StreamUsageRow>();
        private int _detailLoadToken;

        private async Task LoadDeviceDetailsAsync(TweakCamera cam)
        {
            int token = ++_detailLoadToken;
            _detailStatus.Text = "Loading device details...";
            _deviceInfoCard.Visibility = Visibility.Collapsed;
            _streamsCard.Visibility = Visibility.Collapsed;
            _usageCard.Visibility = Visibility.Collapsed;
            _usageStatus.Text = "";

            List<InfoRow> info = null;
            List<StreamGroup> groups = null;
            DeviceDriverSettings driverSettings = null;
            string error = null;

            await Task.Run(() =>
            {
                // hardware identity: typed fields first, then the driver-settings bag
                try
                {
                    info = new List<InfoRow>();
                    var hw = cam.HardwareConfig;
                    if (hw != null)
                    {
                        info.Add(new InfoRow { Key = "Hardware", Value = hw.Name });
                        info.Add(new InfoRow { Key = "Model", Value = hw.Model });
                        info.Add(new InfoRow { Key = "Address", Value = hw.Address });
                        info.Add(new InfoRow { Key = "User name", Value = hw.UserName });
                        info.Add(new InfoRow { Key = "Driver", Value = ShortDriver(hw.HardwareDriverPath) });
                        info.Add(new InfoRow { Key = "Password last changed", Value = hw.PasswordLastModified.ToLocalTime().ToString("g") });
                        try
                        {
                            foreach (HardwareDriverSettings settings in hw.HardwareDriverSettingsFolder.HardwareDriverSettings)
                                foreach (var child in settings.HardwareDriverSettingsChildItems)
                                    AppendPropertyRows(info, child.Properties);
                        }
                        catch (Exception ex)
                        {
                            App.Log("Hardware driver settings: " + ex.Message);
                        }
                    }
                }
                catch (Exception ex)
                {
                    App.Log("Device info: " + ex.Message);
                }

                // per-stream device settings (the Management Client 'Settings' numbers)
                try
                {
                    groups = ReadStreamGroups(cam.Config, out driverSettings);
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                    App.Log("Stream driver settings: " + ex.Message);
                }
            });

            // stream usage rows (which stream is live default / recorded / playback default)
            List<StreamUsageRow> usageRows = null;
            StreamDefinition streamDefinition = null;
            await Task.Run(() =>
            {
                try
                {
                    usageRows = ReadUsageRows(cam.Config, out streamDefinition);
                }
                catch (Exception ex)
                {
                    App.Log("Stream usage load: " + ex.Message);
                }
            });

            if (token != _detailLoadToken)
                return; // user already switched camera

            _currentStreamDefinition = streamDefinition;
            _usageRows = usageRows ?? new List<StreamUsageRow>();
            if (_usageRows.Count > 0)
            {
                _usageList.ItemsSource = _usageRows;
                _usageCard.Visibility = Visibility.Visible;
            }

            if (info != null && info.Count > 0)
            {
                _deviceInfoList.ItemsSource = info.Where(r => !string.IsNullOrWhiteSpace(r.Value)).ToList();
                _deviceInfoCard.Visibility = Visibility.Visible;
            }
            _currentDriverSettings = driverSettings;
            _streamGroupsData = groups ?? new List<StreamGroup>();
            if (_streamGroupsData.Count > 0)
            {
                _streamGroupsList.ItemsSource = _streamGroupsData;
                _streamsCard.Visibility = Visibility.Visible;
            }
            _detailStatus.Text = error != null ? "Some device details unavailable: " + Shorten(error) : "";
        }

        /// <summary>Per-stream driver settings of a camera as editable rows (also used
        /// by the bulk dialog to load the reference camera's values).</summary>
        internal static List<StreamGroup> ReadStreamGroups(Camera config, out DeviceDriverSettings driverSettings)
        {
            driverSettings = null;
            var groups = new List<StreamGroup>();
            foreach (DeviceDriverSettings settings in config.DeviceDriverSettingsFolder.DeviceDriverSettings)
            {
                driverSettings = settings;
                int streamNo = 1;
                foreach (StreamChildItem stream in settings.StreamChildItems)
                {
                    var group = new StreamGroup { Title = "Video stream " + streamNo++ };
                    foreach (string key in stream.Properties.KeysFullName)
                    {
                        string value = null;
                        try { value = stream.Properties.GetValue(key); } catch { }
                        group.Rows.Add(new PropRow
                        {
                            FullKey = key,
                            DisplayKey = DisplayKeyOf(key),
                            Value = value,
                            Original = value
                        });
                    }
                    if (group.Rows.Count > 0)
                        groups.Add(group);
                }
                break; // one settings object per camera
            }
            return groups;
        }

        /// <summary>Stream-usage rows of a camera (also used by the bulk dialog).</summary>
        internal static List<StreamUsageRow> ReadUsageRows(Camera config, out StreamDefinition streamDefinition)
        {
            streamDefinition = null;
            var rows = new List<StreamUsageRow>();
            foreach (StreamDefinition definition in config.StreamFolder.Streams)
            {
                streamDefinition = definition;
                foreach (StreamUsageChildItem child in definition.StreamUsageChildItems)
                {
                    var streamValues = child.StreamReferenceIdValues ?? new Dictionary<string, string>();
                    var liveValues = child.LiveModeValues ?? new Dictionary<string, string>();
                    rows.Add(new StreamUsageRow
                    {
                        Child = child,
                        StreamNames = streamValues.Keys.ToList(),
                        StreamName = streamValues.FirstOrDefault(kv => kv.Value == child.StreamReferenceId).Key
                                     ?? child.StreamReferenceId,
                        LiveModes = liveValues.Keys.ToList(),
                        LiveMode = liveValues.FirstOrDefault(kv => kv.Value == child.LiveMode).Key ?? child.LiveMode,
                        LiveDefault = child.LiveDefault,
                        Record = child.Record,
                        DefaultPlayback = child.DefaultPlayback,
                        UseEdge = child.UseEdge
                    });
                }
                break; // one stream definition per camera
            }
            return rows;
        }

        /// <summary>Adds generic property-bag rows (serial, MAC, firmware, ...) with readable names.</summary>
        private static void AppendPropertyRows(List<InfoRow> info, ConfigurationApiProperties properties)
        {
            foreach (string key in properties.KeysFullName)
            {
                string value = null;
                try { value = properties.GetValue(key); } catch { }
                if (!string.IsNullOrWhiteSpace(value))
                    info.Add(new InfoRow { Key = DisplayKeyOf(key), Value = value });
            }
        }

        /// <summary>"Stream:0.0.1/FPS/{guid}" -> "FPS"; plain keys pass through.</summary>
        internal static string DisplayKeyOf(string key)
        {
            var parts = key.Split('/');
            var core = parts.Length >= 2 ? parts[parts.Length - 2] : parts[0];
            return core;
        }

        private static string ShortDriver(string driverPath)
        {
            if (string.IsNullOrEmpty(driverPath))
                return null;
            var idx = driverPath.LastIndexOf('[');
            return idx > 0 ? driverPath.Substring(0, idx).TrimEnd() : driverPath;
        }

        private async void AddStreamClicked(object sender, RoutedEventArgs e)
        {
            var definition = _currentStreamDefinition;
            var cam = _current;
            if (definition == null || cam == null)
                return;
            _addStreamButton.IsEnabled = false;
            _usageStatus.Text = "Adding stream...";
            _usageStatus.Foreground = (Brush)FindResource("TextDimBrush");
            string error = null;
            await Task.Run(() =>
            {
                try
                {
                    definition.AddStream();
                    definition.Save();
                }
                catch (VideoOS.Platform.NotAuthorizedMIPException) { error = "Your account does not have configuration rights on this site."; }
                catch (Exception ex) { error = ex.Message; }
            });
            _addStreamButton.IsEnabled = true;
            if (error == null)
            {
                _usageStatus.Text = "Stream added - reloading...";
                _usageStatus.Foreground = (Brush)FindResource("GreenBrush");
                _ = LoadDeviceDetailsAsync(cam); // refresh usage rows with the new stream
            }
            else
            {
                _usageStatus.Text = "Add stream failed: " + error;
                _usageStatus.Foreground = (Brush)FindResource("RedBrush");
            }
        }

        private async void SaveUsageClicked(object sender, RoutedEventArgs e)
        {
            var definition = _currentStreamDefinition;
            var rows = _usageRows;
            if (definition == null || rows.Count == 0)
                return;
            _saveUsageButton.IsEnabled = false;
            _usageStatus.Text = "Saving...";
            _usageStatus.Foreground = (Brush)FindResource("TextDimBrush");
            string error = null;
            await Task.Run(() =>
            {
                try
                {
                    foreach (var row in rows)
                    {
                        var child = row.Child;
                        var streamValues = child.StreamReferenceIdValues ?? new Dictionary<string, string>();
                        if (row.StreamName != null && streamValues.TryGetValue(row.StreamName, out var streamId))
                            child.StreamReferenceId = streamId;
                        var liveValues = child.LiveModeValues ?? new Dictionary<string, string>();
                        if (row.LiveMode != null && liveValues.TryGetValue(row.LiveMode, out var liveMode))
                            child.LiveMode = liveMode;
                        child.LiveDefault = row.LiveDefault;
                        child.Record = row.Record;
                        child.DefaultPlayback = row.DefaultPlayback;
                        child.UseEdge = row.UseEdge;
                    }
                    definition.Save();
                }
                catch (VideoOS.Platform.Proxy.ConfigApi.ValidateResultException vex)
                {
                    var first = vex.ValidateResult?.ErrorResults?.FirstOrDefault();
                    error = first != null ? $"Rejected by server: {first.ErrorText}" : "Rejected by server: " + vex.Message;
                }
                catch (VideoOS.Platform.NotAuthorizedMIPException) { error = "Your account does not have configuration rights on this site."; }
                catch (Exception ex) { error = ex.Message; }
            });
            _saveUsageButton.IsEnabled = true;
            if (error == null)
            {
                _usageStatus.Text = "Stream usage saved.";
                _usageStatus.Foreground = (Brush)FindResource("GreenBrush");
            }
            else
            {
                App.Log("Stream usage save: " + error);
                _usageStatus.Text = error;
                _usageStatus.Foreground = (Brush)FindResource("RedBrush");
            }
        }

        private async void SaveStreamsClicked(object sender, RoutedEventArgs e)
        {
            var settings = _currentDriverSettings;
            var changed = _streamGroupsData.SelectMany(g => g.Rows)
                .Where(r => r.Value != r.Original)
                .ToList();
            if (settings == null || changed.Count == 0)
            {
                _streamStatus.Text = "No stream settings were changed.";
                _streamStatus.Foreground = (Brush)FindResource("TextDimBrush");
                return;
            }

            _saveStreamsButton.IsEnabled = false;
            _streamStatus.Text = "Saving...";
            _streamStatus.Foreground = (Brush)FindResource("TextDimBrush");
            string error = null;
            await Task.Run(() =>
            {
                try
                {
                    foreach (var group in _streamGroupsData)
                    {
                        // rows keep their owning stream through FullKey; SetValue is per stream item
                    }
                    // apply through the stream items so each row lands on the right stream
                    int index = 0;
                    foreach (StreamChildItem stream in settings.StreamChildItems)
                    {
                        if (index >= _streamGroupsData.Count)
                            break;
                        foreach (var row in _streamGroupsData[index].Rows.Where(r => r.Value != r.Original))
                            stream.Properties.SetValue(row.FullKey, row.Value);
                        index++;
                    }
                    settings.Save();
                }
                catch (VideoOS.Platform.Proxy.ConfigApi.ValidateResultException vex)
                {
                    var first = vex.ValidateResult?.ErrorResults?.FirstOrDefault();
                    error = first != null ? $"Rejected by server: {first.ErrorText} ({DisplayKeyOf(first.ErrorProperty ?? "")})"
                                          : "Rejected by server: " + vex.Message;
                }
                catch (VideoOS.Platform.NotAuthorizedMIPException)
                {
                    error = "Your account does not have configuration rights on this site.";
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                }
            });
            _saveStreamsButton.IsEnabled = true;
            if (error == null)
            {
                foreach (var row in changed)
                    row.Original = row.Value;
                _streamStatus.Text = "Saved. The device applies new stream settings within a few seconds.";
                _streamStatus.Foreground = (Brush)FindResource("GreenBrush");
            }
            else
            {
                App.Log("Stream settings save: " + error);
                _streamStatus.Text = error;
                _streamStatus.Foreground = (Brush)FindResource("RedBrush");
            }
        }

        #endregion

        private void ShowStatus(string message, bool error, bool success = false)
        {
            _saveStatus.Text = message;
            _saveStatus.Foreground = error ? (Brush)FindResource("RedBrush")
                : success ? (Brush)FindResource("GreenBrush")
                : (Brush)FindResource("TextDimBrush");
        }

        private static string Shorten(string s) => s != null && s.Length > 80 ? s.Substring(0, 80) + "..." : s;

        #endregion
    }
}
