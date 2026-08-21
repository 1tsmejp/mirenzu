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
        public ObservableCollection<TweakRecorder> Recorders { get; } = new ObservableCollection<TweakRecorder>();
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
        }

        public void OnShown()
        {
            if (!_loaded && !_loading)
                _ = LoadAsync();
        }

        /// <summary>Jump straight to a camera's editor (e.g. from the Monitor tab).</summary>
        public void FocusCamera(Guid cameraId)
        {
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

            var result = await Task.Run(() =>
            {
                var sites = new List<TweakSite>();
                foreach (var (name, fqid) in siteNodes)
                {
                    var site = new TweakSite { Name = name };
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
                                    rec.Cameras.Add(new TweakCamera
                                    {
                                        Name = camera.Name,
                                        HardwareName = hardware.Name,
                                        SiteName = name,
                                        Id = id,
                                        Config = camera
                                    });
                                }
                            }
                            if (rec.Cameras.Count > 0)
                                site.Recorders.Add(rec);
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
            int cameraCount = result.Sum(s => s.Recorders.Sum(r => r.Cameras.Count));
            _loadStatus.Text = $"{result.Count} site(s), {cameraCount} camera(s). Select a camera to edit.";
            _loading = false;
            _loaded = true;

            if (_pendingFocus != Guid.Empty)
            {
                var pending = _pendingFocus;
                _pendingFocus = Guid.Empty;
                FocusCamera(pending);
            }
        }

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
        }

        private void LoadEditor(TweakCamera cam)
        {
            _current = cam;
            _editorPlaceholder.Visibility = Visibility.Collapsed;
            _editor.Visibility = Visibility.Visible;
            _editorTitle.Text = cam.Name;
            _editorSubtitle.Text = $"{cam.SiteName}  ·  {cam.HardwareName}";
            _saveStatus.Text = "";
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
