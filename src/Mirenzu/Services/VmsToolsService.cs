using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Mirenzu.Models;

namespace Mirenzu.Services
{
    /// <summary>
    /// Shared MilestonePSTools plumbing used by the Reports tab and the Tweak
    /// Administration panel: module check/install, connect-wrapped script
    /// execution against a site profile, and CSV parsing for result grids.
    /// </summary>
    public static class VmsToolsService
    {
        public static Task<(int Code, string Output)> RunPowerShellAsync(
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

        #region Module check / install

        /// <summary>Installed MilestonePSTools version, or null when the module is missing.</summary>
        public static async Task<string> GetModuleVersionAsync()
        {
            var (code, output) = await RunPowerShellAsync(
                "-Command \"(Get-Module -ListAvailable MilestonePSTools | Sort-Object Version -Descending | Select-Object -First 1).Version.ToString()\"",
                null);
            var version = output.Trim().Split('\n').LastOrDefault()?.Trim();
            bool available = code == 0 && !string.IsNullOrWhiteSpace(version) && char.IsDigit(version.FirstOrDefault());
            return available ? version : null;
        }

        public static async Task<bool> InstallModuleAsync(Action<string> onLine)
        {
            var script =
                "try { " +
                "Install-PackageProvider -Name NuGet -MinimumVersion 2.8.5.201 -Force -Scope CurrentUser | Out-Null; " +
                "Set-PSRepository -Name PSGallery -InstallationPolicy Trusted; " +
                "Install-Module MilestonePSTools -Scope CurrentUser -Force -AllowClobber; " +
                "Write-Output 'INSTALL_OK' } catch { Write-Output ('INSTALL_FAIL: ' + $_.Exception.Message) }";
            var (_, output) = await RunPowerShellAsync($"-Command \"{script}\"", null, onLine);
            return output.Contains("INSTALL_OK");
        }

        #endregion

        #region Connect-wrapped script execution

        public static Dictionary<string, string> BuildSiteEnv(SiteProfile profile)
        {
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

        public static string BuildScript(string body) => @"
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

        /// <summary>Connects to the profile's site, runs a MilestonePSTools body, disconnects.</summary>
        public static async Task<(bool Ok, string Output)> RunVmsScriptAsync(SiteProfile profile,
            string body, Dictionary<string, string> extraEnv = null, Action<string> onLine = null)
        {
            var env = BuildSiteEnv(profile);
            if (extraEnv != null)
                foreach (var kv in extraEnv)
                    env[kv.Key] = kv.Value;
            string scriptPath = Path.Combine(Path.GetTempPath(), "mirenzu-vmstool.ps1");
            File.WriteAllText(scriptPath, BuildScript(body));
            var (code, output) = await RunPowerShellAsync($"-File \"{scriptPath}\"", env, onLine);
            try { File.Delete(scriptPath); } catch { }
            return (code == 0 && output.Contains("REPORT_OK"), output);
        }

        #endregion

        #region Script bodies (shared between Reports and Tweak Administration)

        public const string CamerasReportBody = @"
    Get-VmsCameraReport | Export-Csv -Path $env:MIRENZU_OUT -NoTypeInformation -Encoding UTF8";

        public const string StreamsReportBody = @"
    $rows = foreach ($cam in Get-VmsCamera) {
        foreach ($s in @($cam | Get-VmsCameraStream)) {
            [pscustomobject]@{ Camera=$cam.Name; Stream=$s.Name; DisplayName=$s.DisplayName; Enabled=$s.Enabled;
                               LiveMode=$s.LiveMode; LiveDefault=$s.LiveDefault; PlaybackDefault=$s.PlaybackDefault;
                               Recorded=$s.Recorded; UseEdge=$s.UseEdge }
        }
    }
    $rows | Export-Csv -Path $env:MIRENZU_OUT -NoTypeInformation -Encoding UTF8";

        public const string RolesReportBody = @"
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

        public const string UsersReportBody = @"
    Get-VmsBasicUser | Select-Object Name, Description, Status |
        Export-Csv -Path $env:MIRENZU_OUT -NoTypeInformation -Encoding UTF8";

        public const string ProfilesReportBody = @"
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

        public const string AdaptiveBody = @"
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
    if ($found -eq 0) { Write-Output 'NOTE: no Adaptive attributes found on any client profile - run the client-profiles report to see what this server exposes.' }";

        public const string ExportConfigBody = @"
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
    Write-Output ('EXPORT_DIR: ' + $dir)";

        public const string NewUserBody = @"
    New-VmsBasicUser -Name $env:MIRENZU_NEWUSER -Password (ConvertTo-SecureString $env:MIRENZU_NEWPW -AsPlainText -Force) | Out-Null
    Write-Output ('Created basic user ' + $env:MIRENZU_NEWUSER)
    if ($env:MIRENZU_ROLE) {
        Add-VmsRoleMember -Role (Get-VmsRole -Name $env:MIRENZU_ROLE) -AccountName ('[BASIC]\' + $env:MIRENZU_NEWUSER)
        Write-Output ('Added to role ' + $env:MIRENZU_ROLE)
    }";

        public const string AddRoleMemberBody = @"
    Add-VmsRoleMember -Role (Get-VmsRole -Name $env:MIRENZU_ROLE) -AccountName $env:MIRENZU_ACCOUNT
    Write-Output ('Added ' + $env:MIRENZU_ACCOUNT + ' to ' + $env:MIRENZU_ROLE)";

        public const string RemoveRoleMemberBody = @"
    Remove-VmsRoleMember -Role (Get-VmsRole -Name $env:MIRENZU_ROLE) -AccountName $env:MIRENZU_ACCOUNT
    Write-Output ('Removed ' + $env:MIRENZU_ACCOUNT + ' from ' + $env:MIRENZU_ROLE)";

        public const string RemoveUserBody = @"
    Remove-VmsBasicUser -Name $env:MIRENZU_NEWUSER
    Write-Output ('Removed basic user ' + $env:MIRENZU_NEWUSER)";

        #endregion

        /// <summary>Reads a PSTools CSV export into a DataTable for grid display.</summary>
        public static DataTable LoadCsv(string path)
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
    }
}
