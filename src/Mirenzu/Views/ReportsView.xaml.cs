using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Mirenzu.Services;

namespace Mirenzu.Views
{
    /// <summary>
    /// Reports tab: runs MilestonePSTools (the open-source Milestone PowerShell
    /// module) against a connected site and renders the results in a grid.
    /// Admin actions live in the Tweak tab's Administration panel; both share
    /// the VmsToolsService plumbing.
    /// </summary>
    public partial class ReportsView : UserControl
    {
        private Workspace _workspace;
        private bool _moduleChecked;
        private bool _moduleAvailable;
        private string _lastCsvPath;

        public ReportsView()
        {
            InitializeComponent();
        }

        public void Initialize(Workspace workspace)
        {
            _workspace = workspace;
        }

        public void OnShown()
        {
            _siteCombo.ItemsSource = _workspace.Profiles.Select(p => p.Address).ToList();
            if (_siteCombo.SelectedIndex < 0 && _siteCombo.Items.Count > 0)
                _siteCombo.SelectedIndex = 0;
            if (!_moduleChecked)
                _ = CheckModuleAsync();
        }

        private void AppendConsole(string line)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _consolePanel.Visibility = Visibility.Visible;
                _console.Text += line + Environment.NewLine;
                _consoleScroll.ScrollToEnd();
            }));
        }

        #region Module check / install

        private async System.Threading.Tasks.Task CheckModuleAsync()
        {
            _moduleChecked = true;
            var version = await VmsToolsService.GetModuleVersionAsync();
            _moduleAvailable = version != null;
            if (_moduleAvailable)
            {
                _moduleStatus.Text = "MilestonePSTools " + version;
                _installButton.Visibility = Visibility.Collapsed;
            }
            else
            {
                _moduleStatus.Text = "MilestonePSTools not installed";
                _installButton.Visibility = Visibility.Visible;
            }
        }

        private async void InstallClicked(object sender, RoutedEventArgs e)
        {
            _installButton.IsEnabled = false;
            _status.Text = "Installing MilestonePSTools from the PowerShell Gallery (this can take a few minutes)...";
            var task = _workspace.TaskCenter.Start("Install MilestonePSTools", "Downloading from PSGallery...");
            bool ok = await VmsToolsService.InstallModuleAsync(AppendConsole);
            _installButton.IsEnabled = true;
            if (ok)
            {
                _status.Text = "MilestonePSTools installed.";
                task.Complete("Installed");
                await CheckModuleAsync();
            }
            else
            {
                _status.Text = "Install failed - see console output below.";
                task.Fail("Install failed - see Reports console");
            }
        }

        #endregion

        #region Run report

        private async void RunClicked(object sender, RoutedEventArgs e)
        {
            if (!_moduleAvailable)
            {
                _status.Text = "Install MilestonePSTools first (button top right).";
                return;
            }
            var address = _siteCombo.SelectedItem as string;
            var profile = _workspace.Profiles.FirstOrDefault(p => p.Address == address);
            if (profile == null)
            {
                _status.Text = "Pick a site first.";
                return;
            }
            string reportKind = ((_reportCombo.SelectedItem as ComboBoxItem)?.Tag as string) ?? "cameras";

            _runButton.IsEnabled = false;
            _exportButton.IsEnabled = false;
            _grid.ItemsSource = null;
            _status.Text = "Connecting and generating report (large sites can take a minute)...";
            var task = _workspace.TaskCenter.Start($"Report: {reportKind}", "Connecting to site...");

            string outPath = Path.Combine(Path.GetTempPath(), "mirenzu-report.csv");
            var (ok, _) = await VmsToolsService.RunVmsScriptAsync(profile, ReportBody(reportKind),
                new Dictionary<string, string> { ["MIRENZU_OUT"] = outPath },
                line => { AppendConsole(line); task.Update(line.Length > 80 ? line.Substring(0, 80) : line); });
            _runButton.IsEnabled = true;

            if (!ok || !File.Exists(outPath))
            {
                _status.Text = "Report failed - see console output below.";
                task.Fail("Report failed - see Reports console");
                return;
            }

            try
            {
                task.Update("Parsing report...");
                var table = VmsToolsService.LoadCsv(outPath);
                if (reportKind == "storage")
                    table = AggregateStorage(table);
                _grid.ItemsSource = table.DefaultView;
                _lastCsvPath = outPath;
                _exportButton.IsEnabled = true;
                _status.Text = $"{table.Rows.Count} row(s), {table.Columns.Count} column(s)." +
                    (reportKind == "storage" ? " Aggregated from the per-camera report." : " Click a column header to sort.");
                task.Complete($"{table.Rows.Count} row(s)");
            }
            catch (Exception ex)
            {
                App.Log("Report parse: " + ex.Message);
                _status.Text = "Could not parse report output: " + ex.Message;
                task.Fail("Parse failed: " + ex.Message);
            }
        }

        private static string ReportBody(string kind)
        {
            switch (kind)
            {
                case "streams": return VmsToolsService.StreamsReportBody;
                case "roles": return VmsToolsService.RolesReportBody;
                case "users": return VmsToolsService.UsersReportBody;
                case "profiles": return VmsToolsService.ProfilesReportBody;
                default: return VmsToolsService.CamerasReportBody; // cameras + storage share the full report
            }
        }

        /// <summary>Groups the camera report by recording server, summing any used-space column.</summary>
        private static DataTable AggregateStorage(DataTable cameras)
        {
            string serverCol = cameras.Columns.Cast<DataColumn>()
                .Select(c => c.ColumnName)
                .FirstOrDefault(n => n.IndexOf("RecordingServer", StringComparison.OrdinalIgnoreCase) >= 0);
            var usedCols = cameras.Columns.Cast<DataColumn>()
                .Select(c => c.ColumnName)
                .Where(n => n.IndexOf("UsedSpace", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            n.IndexOf("ActualSize", StringComparison.OrdinalIgnoreCase) >= 0)
                .ToList();
            var result = new DataTable();
            result.Columns.Add("Recording server");
            result.Columns.Add("Cameras", typeof(int));
            foreach (var col in usedCols)
                result.Columns.Add("Total " + col, typeof(double));
            if (serverCol == null)
            {
                var row = result.NewRow();
                row["Recording server"] = "(report has no RecordingServer column - showing raw report instead)";
                result.Rows.Add(row);
                return usedCols.Count == 0 ? cameras : result;
            }
            foreach (var group in cameras.Rows.Cast<DataRow>().GroupBy(r => r[serverCol]?.ToString() ?? ""))
            {
                var row = result.NewRow();
                row["Recording server"] = group.Key;
                row["Cameras"] = group.Count();
                foreach (var col in usedCols)
                {
                    double sum = 0;
                    foreach (var r in group)
                        if (double.TryParse(r[col]?.ToString(), System.Globalization.NumberStyles.Any,
                                System.Globalization.CultureInfo.InvariantCulture, out var v))
                            sum += v;
                    row["Total " + col] = Math.Round(sum, 1);
                }
                result.Rows.Add(row);
            }
            return result;
        }

        private void ExportClicked(object sender, RoutedEventArgs e)
        {
            if (_lastCsvPath == null || !File.Exists(_lastCsvPath))
                return;
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "CSV (*.csv)|*.csv",
                FileName = "mirenzu-report.csv"
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) == true)
            {
                try
                {
                    File.Copy(_lastCsvPath, dialog.FileName, overwrite: true);
                    _status.Text = "Exported to " + dialog.FileName;
                }
                catch (Exception ex)
                {
                    _status.Text = "Export failed: " + ex.Message;
                }
            }
        }

        #endregion
    }
}
