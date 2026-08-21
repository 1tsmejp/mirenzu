using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using MultiSiteViewer.Controls;
using MultiSiteViewer.Models;
using MultiSiteViewer.Services;
using MultiSiteViewer.ViewModels;
using MultiSiteViewer.Windows;

namespace MultiSiteViewer
{
    public partial class MainWindow : Window
    {
        private const int MaxTiles = 9;

        private readonly SiteConnectionService _connectionService = new SiteConnectionService();
        private readonly ProfileStore _profileStore = new ProfileStore();
        private readonly PlaybackService _playback = new PlaybackService();
        private readonly List<SiteProfile> _profiles = new List<SiteProfile>();
        private readonly List<CameraTileControl> _tiles = new List<CameraTileControl>();
        private CameraTileControl _selectedTile;

        public ObservableCollection<SiteNodeViewModel> Sites { get; } = new ObservableCollection<SiteNodeViewModel>();

        public MainWindow()
        {
            DataContext = this;
            InitializeComponent();
            Loaded += OnLoaded;
            Closed += OnWindowClosed;
        }

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            _playback.Initialize();
            _playbackBar.Attach(_playback);

            for (int i = 0; i < MaxTiles; i++)
            {
                var tile = new CameraTileControl();
                tile.Setup(_playback.PlaybackControllerFQID);
                tile.TileSelected += OnTileSelected;
                tile.CameraChanged += OnTileCameraChanged;
                _tiles.Add(tile);
            }
            ApplyGridSize();

            // Auto-reconnect saved sites; each independently, failures shown in the tree.
            _profiles.AddRange(_profileStore.Load());
            foreach (var profile in _profiles)
            {
                var node = await _connectionService.ConnectAsync(profile);
                Sites.Add(node);
            }
        }

        private void OnWindowClosed(object sender, EventArgs e)
        {
            foreach (var tile in _tiles)
                tile.DisconnectViewer();
            _playback.Shutdown();
        }

        #region Sites

        private async void AddSiteClicked(object sender, RoutedEventArgs e)
        {
            var dialog = new SiteAddWindow(_connectionService) { Owner = this };
            if (dialog.ShowDialog() != true)
                return;

            _profiles.Add(dialog.Profile);
            _profileStore.Save(_profiles);

            var node = await _connectionService.ConnectAsync(dialog.Profile);
            Sites.Add(node);
        }

        private void RemoveSiteClicked(object sender, RoutedEventArgs e)
        {
            if (!(_siteTree.SelectedItem is SiteNodeViewModel selected))
            {
                MessageBox.Show(this, "Select a site in the tree first.", "Remove site");
                return;
            }
            // Removal operates on top-level sites; find the root of the selection.
            var root = Sites.FirstOrDefault(s => s == selected || ContainsNode(s, selected));
            if (root == null)
                return;

            _connectionService.Disconnect(root);
            Sites.Remove(root);
            if (root.Profile != null)
            {
                _profiles.Remove(root.Profile);
                _profileStore.Save(_profiles);
            }
        }

        private static bool ContainsNode(SiteNodeViewModel parent, SiteNodeViewModel target)
        {
            return parent.Children.Any(c => c == target || ContainsNode(c, target));
        }

        #endregion

        #region Camera grid

        private void GridSizeChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_tiles.Count > 0)
                ApplyGridSize();
        }

        private void ApplyGridSize()
        {
            int n = 2;
            if (_gridSizeCombo.SelectedItem is ComboBoxItem item && item.Tag is string tag)
                n = int.Parse(tag);
            int visible = n * n;

            _cameraGrid.Children.Clear();
            _cameraGrid.Rows = n;
            _cameraGrid.Columns = n;
            for (int i = 0; i < _tiles.Count; i++)
            {
                if (i < visible)
                {
                    _cameraGrid.Children.Add(_tiles[i]);
                    _tiles[i].ReconnectViewer();
                }
                else
                {
                    _tiles[i].DisconnectViewer();
                    if (_selectedTile == _tiles[i])
                        SelectTile(null);
                }
            }
        }

        private void OnTileSelected(object sender, EventArgs e)
        {
            SelectTile(sender as CameraTileControl);
        }

        private void OnTileCameraChanged(object sender, EventArgs e)
        {
            if (sender == _selectedTile)
                UpdatePtzPanel();
        }

        private void SelectTile(CameraTileControl tile)
        {
            if (_selectedTile != null)
                _selectedTile.SetSelected(false);
            _selectedTile = tile;
            if (_selectedTile != null)
                _selectedTile.SetSelected(true);
            UpdatePtzPanel();
        }

        private void UpdatePtzPanel()
        {
            bool showPtz = _selectedTile != null && _selectedTile.IsPtzCamera;
            _ptzPanelHost.Visibility = showPtz ? Visibility.Visible : Visibility.Collapsed;
            _ptzPanel.SetCamera(showPtz ? _selectedTile.Camera : null);
        }

        #endregion

        #region Playback

        private void PlaybackToggled(object sender, RoutedEventArgs e)
        {
            if (_playback.PlaybackControllerFQID == null)
                return; // fires during InitializeComponent
            bool playback = _playbackToggle.IsChecked == true;
            _playback.SetPlaybackMode(playback);
            _playbackBarHost.Visibility = playback ? Visibility.Visible : Visibility.Collapsed;
            if (playback)
                _playbackBar.ResetWindow();
        }

        #endregion
    }
}
