using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Mirenzu.Models;
using Mirenzu.Services;

namespace Mirenzu.Views
{
    /// <summary>
    /// Reports tab: runs MilestonePSTools (the open-source Milestone PowerShell
    /// module) against a connected site and renders the results in a grid.
    /// The module is installed per-user from the PowerShell Gallery on demand.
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

        #region PowerShell plumbing

        private static Task<(int Code, string Output)> RunPowerShellAsync(
            string arguments, IDictionary<string, string> environment, Action<string> onLine = null)
        {
            return Task.Run(() =>
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = "-NoProfile -ExecutionPolicy Bypass " + arguments,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                if (environment != null)
                    foreach (var kv in environment)
                        psi.EnvironmentVariables[kv.Key] = kv.Value;
                var output = new StringBuilder();
                using (var process = new Process { StartInfo = psi })
                {
                    process.OutputDataReceived += (s, e) => { if (e.Data != null) { output.AppendLine(e.Data); onLine?.Invoke(e.Data); } };
                    process.ErrorDataReceived += (s, e) => { if (e.Data != null) { output.AppendLine(e.Data); onLine?.Invoke(e.Data); } };
                    process.Start();
                    process.BeginOutputReadLine();
                    process.BeginErrorReadLine();
                    process.WaitForExit();
                    return (process.ExitCode, output.ToString());
                }
            });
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

        #endregion

        #region Module check / install

        private async Task CheckModuleAsync()
        {
            _moduleChecked = true;
            var (code, output) = await RunPowerShellAsync(
                "-Command \"(Get-Module -ListAvailable MilestonePSTools | Sort-Object Version -Descending | Select-Object -First 1).Version.ToString()\"",
                null);
            var version = output.Trim().Split('\n').LastOrDefault()?.Trim();
            _moduleAvailable = code == 0 && !string.IsNullOrWhiteSpace(version) && char.IsDigit(version.FirstOrDefault());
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
            var script =
                "try { " +
                "Install-PackageProvider -Name NuGet -MinimumVersion 2.8.5.201 -Force -Scope CurrentUser | Out-Null; " +
                "Set-PSRepository -Name PSGallery -InstallationPolicy Trusted; " +
                "Install-Module MilestonePSTools -Scope CurrentUser -Force -AllowClobber; " +
                "Write-Output 'INSTALL_OK' } catch { Write-Output ('INSTALL_FAIL: ' + $_.Exception.Message) }";
            var (_, output) = await RunPowerShellAsync($"-Command \"{script}\"", null, AppendConsole);
            _installButton.IsEnabled = true;
            if (output.Contains("INSTALL_OK"))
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
            var task = _workspace.TaskCenter.Start($"Report: {profile.Address}", "Connecting to site...");

            string outPath = Path.Combine(Path.GetTempPath(), "mirenzu-report.csv");
            string scriptPath = Path.Combine(Path.GetTempPath(), "mirenzu-report.ps1");
            File.WriteAllText(scriptPath, BuildReportScript());

            var env = new Dictionary<string, string>
            {
                ["MIRENZU_ADDR"] = SiteConnectionService.NormalizeAddress(profile.Address).ToString(),
                ["MIRENZU_OUT"] = outPath
            };
            if (profile.AuthType != SiteAuthType.CurrentUser)
            {
                env["MIRENZU_USER"] = profile.Username ?? "";
                env["MIRENZU_PW"] = ProfileStore.UnprotectPassword(profile.ProtectedPasswordBase64) ?? "";
                env["MIRENZU_BASIC"] = profile.AuthType == SiteAuthType.Basic ? "1" : "0";
            }

            var (code, output) = await RunPowerShellAsync($"-File \"{scriptPath}\"", env,
                line => { AppendConsole(line); task.Update(line.Length > 80 ? line.Substring(0, 80) : line); });
            _runButton.IsEnabled = true;
            try { File.Delete(scriptPath); } catch { }

            if (code != 0 || !File.Exists(outPath) || !output.Contains("REPORT_OK"))
            {
                _status.Text = "Report failed - see console output below.";
                task.Fail("Report failed - see Reports console");
                return;
            }

            try
            {
                task.Update("Parsing report...");
                var table = LoadCsv(outPath);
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

        private static string BuildReportScript() => @"
$ErrorActionPreference = 'Stop'
try {
    Import-Module MilestonePSTools
    $addr = $env:MIRENZU_ADDR
    if ($env:MIRENZU_USER) {
        $sec = ConvertTo-SecureString $env:MIRENZU_PW -AsPlainText -Force
        $cred = New-Object System.Management.Automation.PSCredential($env:MIRENZU_USER, $sec)
        $basic = $env:MIRENZU_BASIC -eq '1'
        if (Get-Command Connect-Vms -ErrorAction SilentlyContinue) {
            Connect-Vms -ServerAddress $addr -Credential $cred -BasicUser:$basic -AcceptEula | Out-Null
        } else {
            Connect-ManagementServer -Server $addr -Credential $cred -BasicUser:$basic -AcceptEula | Out-Null
        }
    } else {
        if (Get-Command Connect-Vms -ErrorAction SilentlyContinue) {
            Connect-Vms -ServerAddress $addr -AcceptEula | Out-Null
        } else {
            Connect-ManagementServer -Server $addr -AcceptEula | Out-Null
        }
    }
    Get-VmsCameraReport | Export-Csv -Path $env:MIRENZU_OUT -NoTypeInformation -Encoding UTF8
    if (Get-Command Disconnect-Vms -ErrorAction SilentlyContinue) { Disconnect-Vms } else { Disconnect-ManagementServer }
    Write-Output 'REPORT_OK'
} catch {
    Write-Output ('REPORT_FAIL: ' + $_.Exception.Message)
    exit 1
}";

        private static DataTable LoadCsv(string path)
        {
            var table = new DataTable();
            using (var parser = new Microsoft.VisualBasic.FileIO.TextFieldParser(path))
            {
                parser.TextFieldType = Microsoft.VisualBasic.FileIO.FieldType.Delimited;
                parser.SetDelimiters(",");
                parser.HasFieldsEnclosedInQuotes = true;
                bool header = true;
                while (!parser.EndOfData)
                {
                    var fields = parser.ReadFields();
                    if (fields == null)
                        continue;
                    if (header)
                    {
                        foreach (var f in fields)
                        {
                            var name = f;
                            int n = 2;
                            while (table.Columns.Contains(name)) name = f + n++;
                            table.Columns.Add(name);
                        }
                        header = false;
                    }
                    else
                    {
                        while (fields.Length > table.Columns.Count)
                            table.Columns.Add("Col" + (table.Columns.Count + 1));
                        var row = table.NewRow();
                        for (int i = 0; i < fields.Length; i++)
                            row[i] = fields[i];
                        table.Rows.Add(row);
                    }
                }
            }
            return table;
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
