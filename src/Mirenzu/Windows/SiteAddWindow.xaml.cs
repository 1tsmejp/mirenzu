using System;
using System.Windows;
using System.Windows.Media;
using Mirenzu.Models;
using Mirenzu.Services;

namespace Mirenzu.Windows
{
    public partial class SiteAddWindow : Window
    {
        private readonly SiteConnectionService _connectionService;

        public SiteProfile Profile { get; private set; }

        public SiteAddWindow(SiteConnectionService connectionService)
        {
            _connectionService = connectionService;
            InitializeComponent();
        }

        /// <summary>Edit mode: prefilled from an existing profile (used to fix a site
        /// that failed to connect, or change credentials/options later).</summary>
        public SiteAddWindow(SiteConnectionService connectionService, SiteProfile existing)
            : this(connectionService)
        {
            Title = "Edit Site";
            _addButton.Content = "Save";
            _addressBox.Text = existing.Address ?? "";
            _authBasic.IsChecked = existing.AuthType == SiteAuthType.Basic;
            _authCurrent.IsChecked = existing.AuthType == SiteAuthType.CurrentUser;
            _authWindows.IsChecked = existing.AuthType == SiteAuthType.Negotiate;
            if (existing.AuthType != SiteAuthType.CurrentUser)
            {
                _usernameBox.Text = existing.Username ?? "";
                _passwordBox.Password = ProfileStore.UnprotectPassword(existing.ProtectedPasswordBase64) ?? "";
            }
            _childSdk.IsChecked = existing.ChildMode == ChildSiteMode.SdkLoaded;
            _childApp.IsChecked = existing.ChildMode == ChildSiteMode.AppLoaded;
            _childNone.IsChecked = existing.ChildMode == ChildSiteMode.None;
            _secureOnlyCheck.IsChecked = existing.IsSecure;
        }

        private void AuthChanged(object sender, RoutedEventArgs e)
        {
            if (_usernameBox == null)
                return; // fires during InitializeComponent
            bool current = _authCurrent.IsChecked == true;
            _usernameBox.IsEnabled = !current;
            _passwordBox.IsEnabled = !current;
            if (current)
                _usernameBox.Text = Environment.UserDomainName + "\\" + Environment.UserName;
        }

        private SiteProfile BuildProfile()
        {
            var authType = _authBasic.IsChecked == true ? SiteAuthType.Basic
                         : _authCurrent.IsChecked == true ? SiteAuthType.CurrentUser
                         : SiteAuthType.Negotiate;
            return new SiteProfile
            {
                Address = _addressBox.Text.Trim(),
                AuthType = authType,
                Username = authType == SiteAuthType.CurrentUser ? null : _usernameBox.Text.Trim(),
                ProtectedPasswordBase64 = authType == SiteAuthType.CurrentUser
                    ? null
                    : ProfileStore.ProtectPassword(_passwordBox.Password),
                ChildMode = _childSdk.IsChecked == true ? ChildSiteMode.SdkLoaded
                          : _childApp.IsChecked == true ? ChildSiteMode.AppLoaded
                          : ChildSiteMode.None,
                IsSecure = _secureOnlyCheck.IsChecked == true
            };
        }

        private bool ValidateForm()
        {
            if (string.IsNullOrWhiteSpace(_addressBox.Text))
            {
                ShowStatus("Enter a server address.", isError: true);
                return false;
            }
            if (_authCurrent.IsChecked != true && string.IsNullOrWhiteSpace(_usernameBox.Text))
            {
                ShowStatus("Enter a username (or choose current Windows user).", isError: true);
                return false;
            }
            return true;
        }

        private async void TestClicked(object sender, RoutedEventArgs e)
        {
            if (!ValidateForm())
                return;
            SetBusy(true, "Contacting server...");
            try
            {
                var item = await _connectionService.TestConnectionAsync(BuildProfile());
                if (item != null)
                    ShowStatus($"Connected: {item.Name}", isError: false);
                else
                    ShowStatus("Unable to contact server with the given address/credentials.", isError: true);
            }
            catch (Exception ex)
            {
                ShowStatus("Connection failed: " + ex.Message, isError: true);
            }
            finally
            {
                SetBusy(false, null);
            }
        }

        private void AddClicked(object sender, RoutedEventArgs e)
        {
            if (!ValidateForm())
                return;
            Profile = BuildProfile();
            DialogResult = true;
            Close();
        }

        private void SetBusy(bool busy, string message)
        {
            _testButton.IsEnabled = !busy;
            _addButton.IsEnabled = !busy;
            if (message != null)
                ShowStatus(message, isError: false);
        }

        private void ShowStatus(string message, bool isError)
        {
            _statusText.Text = message;
            _statusText.Foreground = isError ? Brushes.Firebrick : Brushes.Gray;
        }
    }
}
