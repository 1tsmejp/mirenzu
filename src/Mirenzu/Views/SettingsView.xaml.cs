using System;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Mirenzu.Models;
using Mirenzu.Services;
using Mirenzu.ViewModels;
using Mirenzu.Windows;

namespace Mirenzu.Views
{
    public partial class SettingsView : UserControl
    {
        private Workspace _workspace;
        private bool _loading;
        private string _activeTheme; // the theme actually rendered (chosen at startup)

        public SettingsView()
        {
            InitializeComponent();
        }

        public void Initialize(Workspace workspace)
        {
            _workspace = workspace;
            _loading = true;

            _sitesList.ItemsSource = workspace.Sites;
            _viewsList.ItemsSource = workspace.ViewLayouts;

            foreach (var v in new[] { 5, 10, 15, 30, 60 })
                _tileInterval.Items.Add(v);
            foreach (var v in new[] { 10, 30, 60, 120, 300 })
                _viewInterval.Items.Add(v);
            _tileInterval.SelectedItem = _tileInterval.Items.Cast<int>().Contains(workspace.Settings.TileCarouselSeconds)
                ? workspace.Settings.TileCarouselSeconds : 10;
            _viewInterval.SelectedItem = _viewInterval.Items.Cast<int>().Contains(workspace.Settings.ViewCarouselSeconds)
                ? workspace.Settings.ViewCarouselSeconds : 30;
            _motionCheck.IsChecked = workspace.Settings.ShowMotionInActivity;
            _fullscreenCheck.IsChecked = workspace.Settings.LaunchFullscreen;
            _diagnosticsCheck.IsChecked = workspace.Settings.DiagnosticsOverlay;
            _activeTheme = workspace.Settings.ThemeName ?? "Dark";
            SelectByTag(_themeCombo, _activeTheme);
            SelectByTag(_hwDecodeCombo, workspace.Settings.HardwareDecoding ?? "Auto");
            _brandTitleBox.Text = workspace.Settings.BrandTitle ?? "";
            _brandLogoBox.Text = workspace.Settings.BrandLogoPath ?? "";
            RefreshStartupViews();

            _versionText.Text = "Version " + (Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "1.0");
            workspace.ViewLayouts.CollectionChanged += (s, e) => RefreshStartupViews();
            _loading = false;
        }

        private void RefreshStartupViews()
        {
            var previous = _workspace.Settings.StartupViewName;
            _startupView.Items.Clear();
            _startupView.Items.Add("(none)");
            foreach (var layout in _workspace.ViewLayouts)
                _startupView.Items.Add(layout.DisplayPath);
            _startupView.SelectedItem = !string.IsNullOrEmpty(previous) && _startupView.Items.Contains(previous)
                ? previous : "(none)";
        }

        /// <summary>Fires for any settings control change; applies immediately (Linear-style, no Save button).</summary>
        private void SettingChanged(object sender, RoutedEventArgs e)
        {
            if (_loading || _workspace == null)
                return;
            if (_tileInterval.SelectedItem is int tile)
                _workspace.Settings.TileCarouselSeconds = tile;
            if (_viewInterval.SelectedItem is int view)
                _workspace.Settings.ViewCarouselSeconds = view;
            _workspace.Settings.ShowMotionInActivity = _motionCheck.IsChecked == true;
            _workspace.Settings.LaunchFullscreen = _fullscreenCheck.IsChecked == true;
            _workspace.Settings.DiagnosticsOverlay = _diagnosticsCheck.IsChecked == true;
            _workspace.Settings.StartupViewName = _startupView.SelectedItem as string == "(none)"
                ? null : _startupView.SelectedItem as string;
            _workspace.Settings.ThemeName = TagOf(_themeCombo) ?? "Dark";
            _workspace.Settings.HardwareDecoding = TagOf(_hwDecodeCombo) ?? "Auto";
            _workspace.Settings.BrandTitle = string.IsNullOrWhiteSpace(_brandTitleBox.Text) ? null : _brandTitleBox.Text.Trim();
            _workspace.Settings.BrandLogoPath = string.IsNullOrWhiteSpace(_brandLogoBox.Text) ? null : _brandLogoBox.Text;
            _workspace.SaveSettings();
            App.ApplyHardwareDecoding(_workspace.Settings.HardwareDecoding);
            (Window.GetWindow(this) as MainWindow)?.ApplyDiagnosticsOverlay();
            (Window.GetWindow(this) as MainWindow)?.ApplyBranding();
            // theme only takes effect at startup - offer the restart while it differs
            _restartButton.Visibility = (_workspace.Settings.ThemeName ?? "Dark") != _activeTheme
                ? Visibility.Visible : Visibility.Collapsed;
            SettingsApplied?.Invoke(this, EventArgs.Empty);
        }

        public event EventHandler SettingsApplied;

        private void RestartClicked(object sender, RoutedEventArgs e)
        {
            string exe;
            try
            {
                exe = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
            }
            catch (Exception ex)
            {
                App.Log("Restart: " + ex.Message);
                return;
            }
            if (string.IsNullOrEmpty(exe))
                return;
            // relaunch only after the normal close path has run (walls captured,
            // workspace shut down, servers removed in App.OnExit)
            Application.Current.Exit += (s, args) =>
            {
                try { System.Diagnostics.Process.Start(exe); }
                catch (Exception ex) { App.Log("Restart relaunch: " + ex.Message); }
            };
            Window.GetWindow(this)?.Close();
        }

        private async void AddSiteClicked(object sender, RoutedEventArgs e)
        {
            var dialog = new SiteAddWindow(_workspace.Connections) { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() != true)
                return;
            try
            {
                await _workspace.AddSiteAsync(dialog.Profile);
            }
            catch (Exception ex)
            {
                App.Log("Add site: " + ex);
                MessageBox.Show(Window.GetWindow(this), "Add failed: " + ex.Message, "Add site");
            }
        }

        private void RemoveSiteClicked(object sender, RoutedEventArgs e)
        {
            if (!(_sitesList.SelectedItem is SiteNodeViewModel node))
            {
                MessageBox.Show(Window.GetWindow(this), "Select a site first.", "Remove site");
                return;
            }
            try
            {
                _workspace.RemoveSite(node);
            }
            catch (Exception ex)
            {
                App.Log("Remove site: " + ex);
                MessageBox.Show(Window.GetWindow(this), "Remove failed: " + ex.Message, "Remove site");
            }
        }

        private async void EditSiteClicked(object sender, RoutedEventArgs e)
        {
            if (!(_sitesList.SelectedItem is SiteNodeViewModel node) || node.Profile == null)
            {
                MessageBox.Show(Window.GetWindow(this),
                    "Select a top-level site first (federated children follow their parent).", "Edit site");
                return;
            }
            var dialog = new SiteAddWindow(_workspace.Connections, node.Profile) { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() != true)
                return;
            try
            {
                await _workspace.ReplaceSiteAsync(node, dialog.Profile);
            }
            catch (Exception ex)
            {
                App.Log("Edit site: " + ex);
                MessageBox.Show(Window.GetWindow(this), "Save failed: " + ex.Message, "Edit site");
            }
        }

        private async void RetrySiteClicked(object sender, RoutedEventArgs e)
        {
            if (!(_sitesList.SelectedItem is SiteNodeViewModel node) || node.Profile == null)
            {
                MessageBox.Show(Window.GetWindow(this), "Select a top-level site first.", "Retry site");
                return;
            }
            await _workspace.ReconnectSiteAsync(node);
        }

        /// <summary>The Refresh... button opens its own menu (each entry runs as a
        /// task center task, so progress shows in the tasks chip).</summary>
        private void RefreshMenuClicked(object sender, RoutedEventArgs e)
        {
            _refreshMenuButton.ContextMenu.PlacementTarget = _refreshMenuButton;
            _refreshMenuButton.ContextMenu.IsOpen = true;
        }

        private void RefreshAllClicked(object sender, RoutedEventArgs e)
        {
            _workspace.RefreshCameraTreeTracked();
            _workspace.RefreshMonitoringTracked();
            _ = _workspace.LoadXProtectViewsAsync();
        }

        private void RefreshXpViewsClicked(object sender, RoutedEventArgs e) => _ = _workspace.LoadXProtectViewsAsync();
        private void RefreshCamerasClicked(object sender, RoutedEventArgs e) => _workspace.RefreshCameraTreeTracked();
        private void RefreshMonitoringClicked(object sender, RoutedEventArgs e) => _workspace.RefreshMonitoringTracked();

        private void DeleteViewClicked(object sender, RoutedEventArgs e)
        {
            if (_viewsList.SelectedItem is ViewLayout layout)
                _workspace.DeleteLayout(layout);
        }

        private static void SelectByTag(ComboBox combo, string tag)
        {
            foreach (ComboBoxItem item in combo.Items)
                if ((string)item.Tag == tag) { combo.SelectedItem = item; return; }
            combo.SelectedIndex = 0;
        }

        private static string TagOf(ComboBox combo) => (combo.SelectedItem as ComboBoxItem)?.Tag as string;

        private void BrowseLogoClicked(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "Images (*.png;*.jpg;*.ico)|*.png;*.jpg;*.jpeg;*.ico",
                Title = "Choose a logo image"
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) == true)
            {
                _brandLogoBox.Text = dialog.FileName;
                SettingChanged(sender, e);
            }
        }

        private void ClearLogoClicked(object sender, RoutedEventArgs e)
        {
            _brandLogoBox.Text = "";
            SettingChanged(sender, e);
        }
    }
}
