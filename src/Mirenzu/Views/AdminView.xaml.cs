using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Mirenzu.Models;
using Mirenzu.Services;

namespace Mirenzu.Views
{
    /// <summary>
    /// Tweak > Administration: VMS admin actions (basic users, role membership,
    /// adaptive streaming, configuration export) driven by MilestonePSTools,
    /// with roles/users/client-profile listings in a grid.
    /// </summary>
    public partial class AdminView : UserControl
    {
        private Workspace _workspace;
        private bool _moduleChecked;
        private bool _moduleAvailable;

        public AdminView()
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
            _watermarkPolicy.IsChecked = _workspace.Settings.PlaybackWatermark;
            if (!_moduleChecked)
                _ = CheckModuleAsync();
        }

        private void WatermarkPolicyChanged(object sender, RoutedEventArgs e)
        {
            if (_workspace == null)
                return; // fired during InitializeComponent
            _workspace.SetPlaybackWatermark(_watermarkPolicy.IsChecked == true);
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

        private SiteProfile SelectedProfile()
        {
            var address = _siteCombo.SelectedItem as string;
            var profile = _workspace.Profiles.FirstOrDefault(p => p.Address == address);
            if (profile == null)
                _status.Text = "Pick a site first.";
            return profile;
        }

        private bool EnsureModule()
        {
            if (_moduleAvailable)
                return true;
            _status.Text = "Install MilestonePSTools first (button top right).";
            return false;
        }

        #region Module check / install

        private async Task CheckModuleAsync()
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
                task.Fail("Install failed - see console");
            }
        }

        #endregion

        #region Listings (grid loads)

        private void LoadRolesClicked(object sender, RoutedEventArgs e)
            => _ = LoadListingAsync("Roles & members", VmsToolsService.RolesReportBody);
        private void LoadUsersClicked(object sender, RoutedEventArgs e)
            => _ = LoadListingAsync("Basic users", VmsToolsService.UsersReportBody);
        private void LoadProfilesClicked(object sender, RoutedEventArgs e)
            => _ = LoadListingAsync("Client profiles", VmsToolsService.ProfilesReportBody);

        private async Task LoadListingAsync(string title, string body)
        {
            if (!EnsureModule())
                return;
            var profile = SelectedProfile();
            if (profile == null)
                return;
            _grid.ItemsSource = null;
            _status.Text = $"Loading {title.ToLowerInvariant()}...";
            var task = _workspace.TaskCenter.Start($"Admin: {title}", "Connecting to site...");
            string outPath = Path.Combine(Path.GetTempPath(), "mirenzu-admin.csv");
            var (ok, _) = await VmsToolsService.RunVmsScriptAsync(profile, body,
                new Dictionary<string, string> { ["MIRENZU_OUT"] = outPath },
                line => { AppendConsole(line); task.Update(line.Length > 80 ? line.Substring(0, 80) : line); });
            if (!ok || !File.Exists(outPath))
            {
                _status.Text = title + " failed - see console output below.";
                task.Fail("Failed - see console");
                return;
            }
            try
            {
                var table = VmsToolsService.LoadCsv(outPath);
                _grid.ItemsSource = table.DefaultView;
                _status.Text = $"{title}: {table.Rows.Count} row(s). Click a column header to sort.";
                task.Complete($"{table.Rows.Count} row(s)");
            }
            catch (Exception ex)
            {
                App.Log("Admin listing parse: " + ex.Message);
                _status.Text = "Could not parse the result: " + ex.Message;
                task.Fail("Parse failed");
            }
        }

        #endregion

        #region Users & roles actions

        private async void NewUserClicked(object sender, RoutedEventArgs e)
        {
            if (!EnsureModule())
                return;
            var profile = SelectedProfile();
            if (profile == null)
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
            var (ok, _) = await VmsToolsService.RunVmsScriptAsync(profile, VmsToolsService.NewUserBody,
                new Dictionary<string, string>
                {
                    ["MIRENZU_NEWUSER"] = nameDialog.Value.Trim(),
                    ["MIRENZU_NEWPW"] = passwordDialog.Value,
                    ["MIRENZU_ROLE"] = roleDialog.Value?.Trim() ?? ""
                }, AppendConsole);
            _status.Text = ok
                ? $"Basic user '{nameDialog.Value.Trim()}' created."
                : "User creation failed - see console output below.";
            if (ok) { task.Complete("Created"); _ = LoadListingAsync("Basic users", VmsToolsService.UsersReportBody); }
            else task.Fail("Failed - see console");
        }

        private async void RemoveUserClicked(object sender, RoutedEventArgs e)
        {
            if (!EnsureModule())
                return;
            var profile = SelectedProfile();
            if (profile == null)
                return;
            var nameDialog = new Mirenzu.Windows.TextPromptWindow("Remove basic user",
                "Name of the basic user to remove:", "") { Owner = Window.GetWindow(this) };
            if (nameDialog.ShowDialog() != true || string.IsNullOrWhiteSpace(nameDialog.Value))
                return;
            if (MessageBox.Show(Window.GetWindow(this),
                    $"Remove basic user '{nameDialog.Value.Trim()}' from {profile.Address}?",
                    "Remove basic user", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
                return;
            var task = _workspace.TaskCenter.Start($"Remove basic user {nameDialog.Value.Trim()}", "Connecting to site...");
            var (ok, _) = await VmsToolsService.RunVmsScriptAsync(profile, VmsToolsService.RemoveUserBody,
                new Dictionary<string, string> { ["MIRENZU_NEWUSER"] = nameDialog.Value.Trim() }, AppendConsole);
            _status.Text = ok
                ? $"Basic user '{nameDialog.Value.Trim()}' removed."
                : "User removal failed - see console output below.";
            if (ok) { task.Complete("Removed"); _ = LoadListingAsync("Basic users", VmsToolsService.UsersReportBody); }
            else task.Fail("Failed - see console");
        }

        private void AddRoleMemberClicked(object sender, RoutedEventArgs e) => _ = RoleMemberAsync(add: true);
        private void RemoveRoleMemberClicked(object sender, RoutedEventArgs e) => _ = RoleMemberAsync(add: false);

        private async Task RoleMemberAsync(bool add)
        {
            if (!EnsureModule())
                return;
            var profile = SelectedProfile();
            if (profile == null)
                return;
            string title = add ? "Add role member" : "Remove role member";
            var roleDialog = new Mirenzu.Windows.TextPromptWindow(title,
                "Role name (as in Management Client):", "") { Owner = Window.GetWindow(this) };
            if (roleDialog.ShowDialog() != true || string.IsNullOrWhiteSpace(roleDialog.Value))
                return;
            var accountDialog = new Mirenzu.Windows.TextPromptWindow(title,
                @"Account (DOMAIN\user, or [BASIC]\user for basic users):", "") { Owner = Window.GetWindow(this) };
            if (accountDialog.ShowDialog() != true || string.IsNullOrWhiteSpace(accountDialog.Value))
                return;

            var task = _workspace.TaskCenter.Start($"{title}: {roleDialog.Value.Trim()}", "Connecting to site...");
            var (ok, _) = await VmsToolsService.RunVmsScriptAsync(profile,
                add ? VmsToolsService.AddRoleMemberBody : VmsToolsService.RemoveRoleMemberBody,
                new Dictionary<string, string>
                {
                    ["MIRENZU_ROLE"] = roleDialog.Value.Trim(),
                    ["MIRENZU_ACCOUNT"] = accountDialog.Value.Trim()
                }, AppendConsole);
            _status.Text = ok
                ? $"{(add ? "Added" : "Removed")} '{accountDialog.Value.Trim()}' {(add ? "to" : "from")} role '{roleDialog.Value.Trim()}'."
                : "Role member change failed - see console output below.";
            if (ok) { task.Complete("Done"); _ = LoadListingAsync("Roles & members", VmsToolsService.RolesReportBody); }
            else task.Fail("Failed - see console");
        }

        #endregion

        #region Adaptive streaming + config export

        private async void AdaptiveApplyClicked(object sender, RoutedEventArgs e)
        {
            if (!EnsureModule())
                return;
            var profile = SelectedProfile();
            if (profile == null)
                return;
            bool enable = _adaptiveCombo.SelectedIndex == 0;
            var task = _workspace.TaskCenter.Start(
                (enable ? "Enable" : "Disable") + " adaptive streaming", "Connecting to site...");
            _status.Text = "Updating adaptive streaming on all Smart Client profiles...";
            var (ok, output) = await VmsToolsService.RunVmsScriptAsync(profile, VmsToolsService.AdaptiveBody,
                new Dictionary<string, string> { ["MIRENZU_ADAPTIVE"] = enable ? "1" : "0" }, AppendConsole);
            if (ok && output.Contains("SET "))
            {
                _status.Text = "Adaptive streaming updated - details in the console. Smart Clients pick it up on next login.";
                task.Complete("Updated");
            }
            else if (ok)
            {
                _status.Text = "No adaptive-streaming attributes were found - load the client-profile audit to see what this server exposes.";
                task.Complete("No matching attributes");
            }
            else
            {
                _status.Text = "Adaptive streaming update failed - see console output below.";
                task.Fail("Failed - see console");
            }
        }

        private async void ExportConfigClicked(object sender, RoutedEventArgs e)
        {
            if (!EnsureModule())
                return;
            var profile = SelectedProfile();
            if (profile == null)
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
            var (ok, output) = await VmsToolsService.RunVmsScriptAsync(profile, VmsToolsService.ExportConfigBody,
                new Dictionary<string, string> { ["MIRENZU_DIR"] = folder }, AppendConsole);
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
                task.Fail("Export failed - see console");
            }
        }

        #endregion
    }
}
