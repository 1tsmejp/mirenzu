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

        #region Script plumbing (connect preamble + generic runner)

        /// <summary>Connection env vars for the selected site profile; null (with a status message) when none picked.</summary>
        private Dictionary<string, string> BuildSiteEnv()
        {
            var address = _siteCombo.SelectedItem as string;
            var profile = _workspace.Profiles.FirstOrDefault(p => p.Address == address);
            if (profile == null)
            {
                _status.Text = "Pick a site first.";
                return null;
            }
            var env = new Dictionary<string, string>
            {
                ["MIRENZU_ADDR"] = SiteConnectionService.NormalizeAddress(profile.Address).ToString()
            };
            if (profile.AuthType != SiteAuthType.CurrentUser)
            {
                env["MIRENZU_USER"] = profile.Username ?? "";
                env["MIRENZU_PW"] = ProfileStore.UnprotectPassword(profile.ProtectedPasswordBase64) ?? "";
                env["MIRENZU_BASIC"] = profile.AuthType == SiteAuthType.Basic ? "1" : "0";
            }
            return env;
        }

        private static string BuildScript(string body) => @"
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
" + body + @"
    if (Get-Command Disconnect-Vms -ErrorAction SilentlyContinue) { Disconnect-Vms } else { Disconnect-ManagementServer }
    Write-Output 'REPORT_OK'
} catch {
    Write-Output ('REPORT_FAIL: ' + $_.Exception.Message)
    exit 1
}";

        /// <summary>Connects to the selected site and runs a MilestonePSTools body; output
        /// streams into the console panel and the given TaskCenter task.</summary>
        private async Task<(bool Ok, string Output)> RunVmsScriptAsync(AppTask task, string body,
            Dictionary<string, string> extraEnv = null)
        {
            var env = BuildSiteEnv();
            if (env == null)
                return (false, "");
            if (extraEnv != null)
                foreach (var kv in extraEnv)
                    env[kv.Key] = kv.Value;
            string scriptPath = Path.Combine(Path.GetTempPath(), "mirenzu-vmstool.ps1");
            File.WriteAllText(scriptPath, BuildScript(body));
            var (code, output) = await RunPowerShellAsync($"-File \"{scriptPath}\"", env,
                line => { AppendConsole(line); task.Update(line.Length > 80 ? line.Substring(0, 80) : line); });
            try { File.Delete(scriptPath); } catch { }
            return (code == 0 && output.Contains("REPORT_OK"), output);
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
            string reportKind = ((_reportCombo.SelectedItem as ComboBoxItem)?.Tag as string) ?? "cameras";

            _runButton.IsEnabled = false;
            _exportButton.IsEnabled = false;
            _grid.ItemsSource = null;
            _status.Text = "Connecting and generating report (large sites can take a minute)...";
            var task = _workspace.TaskCenter.Start($"Report: {reportKind}", "Connecting to site...");

            string outPath = Path.Combine(Path.GetTempPath(), "mirenzu-report.csv");
            var (ok, _) = await RunVmsScriptAsync(task, ReportBody(reportKind),
                new Dictionary<string, string> { ["MIRENZU_OUT"] = outPath });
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

        private static string ReportBody(string kind)
        {
            switch (kind)
            {
                case "streams":
                    return @"
    $rows = foreach ($cam in Get-VmsCamera) {
        foreach ($s in @($cam | Get-VmsCameraStream)) {
            [pscustomobject]@{ Camera=$cam.Name; Stream=$s.Name; DisplayName=$s.DisplayName; Enabled=$s.Enabled;
                               LiveMode=$s.LiveMode; LiveDefault=$s.LiveDefault; PlaybackDefault=$s.PlaybackDefault;
                               Recorded=$s.Recorded; UseEdge=$s.UseEdge }
        }
    }
    $rows | Export-Csv -Path $env:MIRENZU_OUT -NoTypeInformation -Encoding UTF8";
                case "roles":
                    return @"
    $rows = foreach ($r in Get-VmsRole) {
        $members = @(); try { $members = @(Get-VmsRoleMember -Role $r) } catch {}
        if ($members.Count -eq 0) { [pscustomobject]@{ Role=$r.Name; Member='(no members)' } }
        else { foreach ($m in $members) {
            $name = $null
            foreach ($p in 'DisplayName','AccountName','Name','Sid') {
                if ($m.PSObject.Properties[$p] -and $m.$p) { $name = [string]$m.$p; break }
            }
            if (-not $name) { $name = [string]$m }
            [pscustomobject]@{ Role=$r.Name; Member=$name }
        } }
    }
    $rows | Export-Csv -Path $env:MIRENZU_OUT -NoTypeInformation -Encoding UTF8";
                case "users":
                    return @"
    Get-VmsBasicUser | Select-Object Name, Description, Status |
        Export-Csv -Path $env:MIRENZU_OUT -NoTypeInformation -Encoding UTF8";
                case "profiles":
                    return @"
    $rows = foreach ($p in Get-VmsClientProfile) {
        try {
            $attrs = Get-VmsClientProfileAttributes -ClientProfile $p
            if ($attrs -is [System.Collections.IDictionary]) {
                foreach ($k in $attrs.Keys) { [pscustomobject]@{ Profile=$p.Name; Attribute=[string]$k; Value=[string]$attrs[$k] } }
            } else {
                foreach ($prop in $attrs.PSObject.Properties) { [pscustomobject]@{ Profile=$p.Name; Attribute=$prop.Name; Value=[string]$prop.Value } }
            }
        } catch { [pscustomobject]@{ Profile=$p.Name; Attribute='(error)'; Value=$_.Exception.Message } }
    }
    $rows | Export-Csv -Path $env:MIRENZU_OUT -NoTypeInformation -Encoding UTF8";
                default: // cameras + storage share the full camera report
                    return @"
    Get-VmsCameraReport | Export-Csv -Path $env:MIRENZU_OUT -NoTypeInformation -Encoding UTF8";
            }
        }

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

        #region Admin tools

        private async void ExportConfigClicked(object sender, RoutedEventArgs e)
        {
            if (!EnsureModule())
                return;
            string folder;
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog
            { Description = "Folder for the VMS configuration export" })
            {
                if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK)
                    return;
                folder = dialog.SelectedPath;
            }
            var task = _workspace.TaskCenter.Start("Export VMS configuration", "Connecting to site...");
            _status.Text = "Exporting VMS configuration (each section reports OK or SKIP in the console)...";
            var (ok, output) = await RunVmsScriptAsync(task, @"
    $dir = Join-Path $env:MIRENZU_DIR ('vms-config-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    function Try-Step($name, [scriptblock]$sb) {
        try { & $sb; Write-Output ('OK: ' + $name) }
        catch { Write-Output ('SKIP: ' + $name + ' - ' + $_.Exception.Message) }
    }
    Try-Step 'Camera report'   { Get-VmsCameraReport | Export-Csv -Path (Join-Path $dir 'cameras.csv') -NoTypeInformation -Encoding UTF8 }
    Try-Step 'Hardware'        { Export-VmsHardware -Path (Join-Path $dir 'hardware.csv') }
    Try-Step 'Roles'           { Get-VmsRole | Export-VmsRole -Path (Join-Path $dir 'roles.json') }
    Try-Step 'View groups'     { Get-VmsViewGroup | Export-VmsViewGroup -Path (Join-Path $dir 'viewgroups.json') }
    Try-Step 'Rules'           { Get-VmsRule | Export-VmsRule -Path (Join-Path $dir 'rules.json') }
    Try-Step 'Client profiles' { Get-VmsClientProfile | Export-VmsClientProfile -Path (Join-Path $dir 'clientprofiles.json') }
    Try-Step 'Basic users'     { Get-VmsBasicUser | Select-Object Name, Description, Status | Export-Csv -Path (Join-Path $dir 'basicusers.csv') -NoTypeInformation -Encoding UTF8 }
    Write-Output ('EXPORT_DIR: ' + $dir)",
                new Dictionary<string, string> { ["MIRENZU_DIR"] = folder });
            if (ok)
            {
                var dirLine = output.Split('\n').Select(l => l.Trim())
                    .FirstOrDefault(l => l.StartsWith("EXPORT_DIR: "));
                var dir = dirLine?.Substring("EXPORT_DIR: ".Length) ?? folder;
                _status.Text = "VMS configuration exported to " + dir +
                    (output.Contains("SKIP:") ? " (some sections skipped - see console)." : ".");
                task.Complete("Exported to " + dir);
                try { Process.Start("explorer.exe", "\"" + dir + "\""); } catch { }
            }
            else
            {
                _status.Text = "Configuration export failed - see console output below.";
                task.Fail("Export failed - see Reports console");
            }
        }

        private async void AdaptiveApplyClicked(object sender, RoutedEventArgs e)
        {
            if (!EnsureModule())
                return;
            bool enable = _adaptiveCombo.SelectedIndex == 0;
            var task = _workspace.TaskCenter.Start(
                (enable ? "Enable" : "Disable") + " adaptive streaming", "Connecting to site...");
            _status.Text = "Updating adaptive streaming on all Smart Client profiles...";
            var (ok, output) = await RunVmsScriptAsync(task, @"
    $desired = $env:MIRENZU_ADAPTIVE -eq '1'
    $found = 0
    foreach ($p in Get-VmsClientProfile) {
        try {
            $attrs = Get-VmsClientProfileAttributes -ClientProfile $p
            $keys = @()
            if ($attrs -is [System.Collections.IDictionary]) { $keys = @($attrs.Keys | Where-Object { $_ -match 'Adaptive' }) }
            else { $keys = @($attrs.PSObject.Properties.Name | Where-Object { $_ -match 'Adaptive' }) }
            foreach ($k in $keys) {
                try {
                    $change = @{}
                    $change[[string]$k] = $desired
                    Set-VmsClientProfileAttributes -ClientProfile $p -Attributes $change
                    $found++
                    Write-Output ('SET ' + $p.Name + '.' + $k + ' = ' + $desired)
                } catch { Write-Output ('FAIL ' + $p.Name + '.' + $k + ': ' + $_.Exception.Message) }
            }
        } catch { Write-Output ('SKIP profile ' + $p.Name + ': ' + $_.Exception.Message) }
    }
    if ($found -eq 0) { Write-Output 'NOTE: no Adaptive attributes found on any client profile - run the client-profiles report to see what this server exposes.' }",
                new Dictionary<string, string> { ["MIRENZU_ADAPTIVE"] = enable ? "1" : "0" });
            if (ok && output.Contains("SET "))
            {
                _status.Text = "Adaptive streaming updated - details in the console. Smart Clients pick it up on next login.";
                task.Complete("Updated");
            }
            else if (ok)
            {
                _status.Text = "No adaptive-streaming attributes were found - see console (run the client-profiles report to audit names).";
                task.Complete("No matching attributes");
            }
            else
            {
                _status.Text = "Adaptive streaming update failed - see console output below.";
                task.Fail("Failed - see Reports console");
            }
        }

        private async void NewUserClicked(object sender, RoutedEventArgs e)
        {
            if (!EnsureModule())
                return;
            var nameDialog = new Mirenzu.Windows.TextPromptWindow("New basic user",
                "User name for the new basic user:", "") { Owner = Window.GetWindow(this) };
            if (nameDialog.ShowDialog() != true || string.IsNullOrWhiteSpace(nameDialog.Value))
                return;
            var passwordDialog = new Mirenzu.Windows.TextPromptWindow("New basic user",
                $"Password for '{nameDialog.Value.Trim()}':", "") { Owner = Window.GetWindow(this) };
            if (passwordDialog.ShowDialog() != true || string.IsNullOrEmpty(passwordDialog.Value))
                return;
            var roleDialog = new Mirenzu.Windows.TextPromptWindow("New basic user",
                "Role to add the user to (blank = none):", "") { Owner = Window.GetWindow(this) };
            if (roleDialog.ShowDialog() != true)
                return;

            var task = _workspace.TaskCenter.Start($"Create basic user {nameDialog.Value.Trim()}", "Connecting to site...");
            var (ok, _) = await RunVmsScriptAsync(task, @"
    New-VmsBasicUser -Name $env:MIRENZU_NEWUSER -Password (ConvertTo-SecureString $env:MIRENZU_NEWPW -AsPlainText -Force) | Out-Null
    Write-Output ('Created basic user ' + $env:MIRENZU_NEWUSER)
    if ($env:MIRENZU_ROLE) {
        Add-VmsRoleMember -Role (Get-VmsRole -Name $env:MIRENZU_ROLE) -AccountName ('[BASIC]\' + $env:MIRENZU_NEWUSER)
        Write-Output ('Added to role ' + $env:MIRENZU_ROLE)
    }",
                new Dictionary<string, string>
                {
                    ["MIRENZU_NEWUSER"] = nameDialog.Value.Trim(),
                    ["MIRENZU_NEWPW"] = passwordDialog.Value,
                    ["MIRENZU_ROLE"] = roleDialog.Value?.Trim() ?? ""
                });
            _status.Text = ok ? $"Basic user '{nameDialog.Value.Trim()}' created." : "User creation failed - see console output below.";
            if (ok) task.Complete("Created"); else task.Fail("Failed - see Reports console");
        }

        private void AddRoleMemberClicked(object sender, RoutedEventArgs e) => _ = RoleMemberAsync(add: true);
        private void RemoveRoleMemberClicked(object sender, RoutedEventArgs e) => _ = RoleMemberAsync(add: false);

        private async Task RoleMemberAsync(bool add)
        {
            if (!EnsureModule())
                return;
            var roleDialog = new Mirenzu.Windows.TextPromptWindow(add ? "Add role member" : "Remove role member",
                "Role name (as in Management Client):", "") { Owner = Window.GetWindow(this) };
            if (roleDialog.ShowDialog() != true || string.IsNullOrWhiteSpace(roleDialog.Value))
                return;
            var accountDialog = new Mirenzu.Windows.TextPromptWindow(add ? "Add role member" : "Remove role member",
                @"Account (DOMAIN\user, or [BASIC]\user for basic users):", "") { Owner = Window.GetWindow(this) };
            if (accountDialog.ShowDialog() != true || string.IsNullOrWhiteSpace(accountDialog.Value))
                return;

            var task = _workspace.TaskCenter.Start(
                (add ? "Add member to role " : "Remove member from role ") + roleDialog.Value.Trim(), "Connecting to site...");
            string body = add
                ? @"
    Add-VmsRoleMember -Role (Get-VmsRole -Name $env:MIRENZU_ROLE) -AccountName $env:MIRENZU_ACCOUNT
    Write-Output ('Added ' + $env:MIRENZU_ACCOUNT + ' to ' + $env:MIRENZU_ROLE)"
                : @"
    Remove-VmsRoleMember -Role (Get-VmsRole -Name $env:MIRENZU_ROLE) -AccountName $env:MIRENZU_ACCOUNT
    Write-Output ('Removed ' + $env:MIRENZU_ACCOUNT + ' from ' + $env:MIRENZU_ROLE)";
            var (ok, _) = await RunVmsScriptAsync(task, body, new Dictionary<string, string>
            {
                ["MIRENZU_ROLE"] = roleDialog.Value.Trim(),
                ["MIRENZU_ACCOUNT"] = accountDialog.Value.Trim()
            });
            _status.Text = ok
                ? $"{(add ? "Added" : "Removed")} '{accountDialog.Value.Trim()}' {(add ? "to" : "from")} role '{roleDialog.Value.Trim()}'."
                : "Role member change failed - see console output below.";
            if (ok) task.Complete("Done"); else task.Fail("Failed - see Reports console");
        }

        private bool EnsureModule()
        {
            if (_moduleAvailable)
                return true;
            _status.Text = "Install MilestonePSTools first (button top right).";
            return false;
        }

        #endregion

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
