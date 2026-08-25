using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Mirenzu.Services;
using VideoOS.Platform;

namespace Mirenzu.Windows
{
    /// <summary>Collects cameras, time range, format and destination, then hands the
    /// job to ExportService (progress shows in the Task Center).</summary>
    public partial class ExportWindow : Window
    {
        public class CameraChoice
        {
            public Item Item { get; set; }
            public string Name { get; set; }
            public bool Selected { get; set; }
        }

        private readonly Workspace _workspace;
        private readonly List<CameraChoice> _choices;

        public ExportWindow(Workspace workspace, List<Item> cameras, Item selected,
            DateTime defaultStartUtc, DateTime defaultEndUtc)
        {
            InitializeComponent();
            _workspace = workspace;
            bool hasSelected = selected != null;
            _choices = cameras.Select(c => new CameraChoice
            {
                Item = c,
                Name = c.Name,
                Selected = !hasSelected || c.FQID.ObjectId == selected.FQID.ObjectId
            }).ToList();
            _cameraList.ItemsSource = _choices;
            var now = DateTime.UtcNow;
            if (defaultEndUtc > now)
                defaultEndUtc = now;
            _fromBox.Text = defaultStartUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
            _toBox.Text = defaultEndUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
            _folderBox.Text = ExportService.DefaultFolder(workspace);
            _watermarkCheck.IsChecked = workspace.Settings.PlaybackWatermark;
            if (workspace.Settings.PlaybackWatermark)
            {
                // station policy (Tweak > Administration): the watermark cannot be opted out of
                _watermarkCheck.IsEnabled = false;
                _watermarkCheck.ToolTip = "Enforced by your administrator (Tweak > Administration > Viewing station).";
            }
        }

        private void FormatChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_aviOptions != null)
                _aviOptions.Visibility = _formatCombo.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void BrowseClicked(object sender, RoutedEventArgs e)
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "Export destination folder",
                SelectedPath = System.IO.Directory.Exists(_folderBox.Text) ? _folderBox.Text : ""
            })
            {
                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    _folderBox.Text = dialog.SelectedPath;
            }
        }

        private void StartClicked(object sender, RoutedEventArgs e)
        {
            var cameras = _choices.Where(c => c.Selected).Select(c => c.Item).ToList();
            if (cameras.Count == 0) { ShowError("Select at least one camera."); return; }
            if (!DateTime.TryParse(_fromBox.Text, out var fromLocal) ||
                !DateTime.TryParse(_toBox.Text, out var toLocal))
            { ShowError("Times must be yyyy-MM-dd HH:mm:ss (local time)."); return; }
            var startUtc = DateTime.SpecifyKind(fromLocal, DateTimeKind.Local).ToUniversalTime();
            var endUtc = DateTime.SpecifyKind(toLocal, DateTimeKind.Local).ToUniversalTime();
            if (endUtc <= startUtc) { ShowError("The end time must be after the start time."); return; }
            if ((endUtc - startUtc).TotalHours > 4 &&
                MessageBox.Show(this,
                    $"That is a {(endUtc - startUtc).TotalHours:0.#} hour window per camera - exports this long " +
                    "can take a while and produce very large files. Continue?",
                    "Export", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
                return;
            if (string.IsNullOrWhiteSpace(_folderBox.Text)) { ShowError("Pick a destination folder."); return; }

            bool mkv = _formatCombo.SelectedIndex != 1;
            int width = 1920, height = 1080;
            if (((_resolutionCombo.SelectedItem as ComboBoxItem)?.Tag as string)?.Split(',') is string[] parts &&
                parts.Length == 2)
            {
                int.TryParse(parts[0], out width);
                int.TryParse(parts[1], out height);
            }

            _workspace.Settings.ExportFolder = _folderBox.Text.Trim();
            _workspace.SaveSettings();

            ExportService.Run(_workspace, new ExportRequest
            {
                Cameras = cameras,
                StartUtc = startUtc,
                EndUtc = endUtc,
                Folder = _folderBox.Text.Trim(),
                UseMkv = mkv,
                Width = width,
                Height = height,
                BurnTimestamp = !mkv && _timestampCheck.IsChecked == true,
                WatermarkText = !mkv && _watermarkCheck.IsChecked == true
                    ? Views.PlaybackView.ActiveUserName(_workspace) + "  " + DateTime.Now.ToString("g")
                    : null
            });
            DialogResult = true;
            Close();
        }

        private void ShowError(string message)
        {
            _errorText.Text = message;
            _errorText.Visibility = Visibility.Visible;
        }
    }
}
