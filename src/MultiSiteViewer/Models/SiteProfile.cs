namespace MultiSiteViewer.Models
{
    public enum SiteAuthType
    {
        Negotiate,      // Windows / AD credentials
        Basic,          // XProtect basic user
        CurrentUser     // logged-on Windows identity
    }

    public enum ChildSiteMode
    {
        None,           // master site only
        SdkLoaded,      // SDK loads child sites (masterOnly = false)
        AppLoaded       // app recursively adds each child site
    }

    public class SiteProfile
    {
        public string Address { get; set; }
        public SiteAuthType AuthType { get; set; }
        public string Username { get; set; }
        // DPAPI-protected (CurrentUser scope), Base64. Never plaintext.
        public string ProtectedPasswordBase64 { get; set; }
        public ChildSiteMode ChildMode { get; set; }
        public bool IsSecure { get; set; }
    }
}
