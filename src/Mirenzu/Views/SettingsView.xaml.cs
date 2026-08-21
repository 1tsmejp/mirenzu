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
                _startupView.Items.Add(layout.Name);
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
            _workspace.SaveSettings();
            (Window.GetWindow(this) as MainWindow)?.ApplyDiagnosticsOverlay();
            SettingsApplied?.Invoke(this, EventArgs.Empty);
        }

        public event EventHandler SettingsApplied;

        private async void AddSiteClicked(object sender, RoutedEventArgs e)
        {
            var dialog = new SiteAddWindow(_workspace.Connections) { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() == true)
                await _workspace.AddSiteAsync(dialog.Profile);
        }

        private void RemoveSiteClicked(object sender, RoutedEventArgs e)
        {
            if (_sitesList.SelectedItem is SiteNodeViewModel node)
                _workspace.RemoveSite(node);
            else
                MessageBox.Show(Window.GetWindow(this), "Select a site first.", "Remove site");
        }

        private void DeleteViewClicked(object sender, RoutedEventArgs e)
        {
            if (_viewsList.SelectedItem is ViewLayout layout)
                _workspace.DeleteLayout(layout);
        }
    }
}
