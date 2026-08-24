using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using VideoOS.Platform;
using VideoOS.Platform.SDK.Interface;

namespace Mirenzu.Services
{
    /// <summary>What the logged-in role may do on one site. Defaults are permissive:
    /// the server enforces the real limits, this only drives UI trimming.</summary>
    public class SitePermissions
    {
        public bool Loaded { get; internal set; }
        public bool Live { get; internal set; } = true;
        public bool Playback { get; internal set; } = true;
        public bool Setup { get; internal set; } = true;
        public bool Report { get; internal set; } = true;
        /// <summary>Configuration API readable = effectively an admin (gates Tweak/Reports/Admin).</summary>
        public bool ConfigApi { get; internal set; } = true;
    }

    /// <summary>
    /// Phase 1 of docs/PERMISSIONS.md: per-site application gates.
    /// The Smart Client flags (Live/Browse/Setup/Report) come from the
    /// ConfigurationInfo the SDK already fetched during login - read via one
    /// reflection hop (SDKConfiguration.FindSystemInfo -> LoginServer ->
    /// CorporateSystemInfo) and cast to the PUBLIC IConfigurationInfo interface,
    /// so every auth mode (AD, basic, OAuth) is covered without extra calls.
    /// Admin capability is probed with a cheap Config API read.
    /// The server enforces everything regardless; a fetch failure logs and stays
    /// permissive so nothing breaks on exotic servers.
    /// </summary>
    public class PermissionService
    {
        private readonly object _lock = new object();
        private readonly Dictionary<Guid, SitePermissions> _sites = new Dictionary<Guid, SitePermissions>();

        /// <summary>Raised (on a worker thread) whenever a site's permissions finish loading.</summary>
        public event Action Changed;

        public SitePermissions ForSite(Guid serverId)
        {
            lock (_lock)
                return _sites.TryGetValue(serverId, out var p) ? p : new SitePermissions();
        }

        private bool Any(Func<SitePermissions, bool> allows)
        {
            lock (_lock)
            {
                // permissive until at least one site has reported in
                if (_sites.Count == 0 || _sites.Values.All(p => !p.Loaded))
                    return true;
                return _sites.Values.Where(p => p.Loaded).Any(allows);
            }
        }

        public bool AnyPlayback => Any(p => p.Playback);
        public bool AnyConfigApi => Any(p => p.ConfigApi);
        public bool AnyReport => Any(p => p.ConfigApi); // Reports runs on Config API (MilestonePSTools)

        public void LoadSite(Item siteItem)
        {
            if (siteItem == null)
                return;
            var serverId = siteItem.FQID.ServerId.Id;
            Task.Run(() =>
            {
                var perms = new SitePermissions();
                try
                {
                    var security = ReadSmartClientSecurity(siteItem.FQID.ServerId);
                    if (security != null)
                    {
                        perms.Live = security.SmartClientLive;
                        perms.Playback = security.SmartClientBrowse;
                        perms.Setup = security.SmartClientSetup;
                        perms.Report = security.SmartClientReport;
                    }
                    else
                    {
                        App.Log($"Permissions {siteItem.Name}: no SmartClientSecurity available - staying permissive");
                    }
                }
                catch (Exception ex)
                {
                    App.Log($"Permissions {siteItem.Name}: {ex.Message} - staying permissive");
                }

                try
                {
                    var management = new VideoOS.Platform.ConfigurationItems.ManagementServer(siteItem.FQID);
                    var _ = management.RecordingServerFolder.RecordingServers.Count;
                    perms.ConfigApi = true;
                }
                catch (NotAuthorizedMIPException)
                {
                    perms.ConfigApi = false;
                }
                catch (Exception ex)
                {
                    App.Log($"Permissions {siteItem.Name}: config probe {ex.Message} - staying permissive");
                }

                perms.Loaded = true;
                lock (_lock)
                    _sites[serverId] = perms;
                App.Log($"Permissions {siteItem.Name}: live={perms.Live} playback={perms.Playback} " +
                        $"setup={perms.Setup} report={perms.Report} configApi={perms.ConfigApi}");
                Changed?.Invoke();
            });
        }

        /// <summary>Reads the role's Smart Client flags from the login-time ConfigurationInfo.
        /// FindSystemInfo/LoginServer are the only non-public steps; the result is the
        /// public IConfigurationInfo, so this degrades to null (permissive) if Milestone
        /// reshuffles internals.</summary>
        private static ISmartClientSecurityInfo ReadSmartClientSecurity(ServerId serverId)
        {
            var configuration = Configuration.Instance;
            var find = configuration.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .FirstOrDefault(m => m.Name == "FindSystemInfo" && m.GetParameters().Length == 1 &&
                                     m.GetParameters()[0].ParameterType.IsInstanceOfType(serverId));
            var systemInfo = find?.Invoke(configuration, new object[] { serverId });
            if (systemInfo == null)
                return null;
            var loginServer = systemInfo.GetType()
                .GetProperty("LoginServer", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?
                .GetValue(systemInfo);
            var corporate = loginServer?.GetType()
                .GetProperty("CorporateSystemInfo", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?
                .GetValue(loginServer) as IConfigurationInfo;
            return corporate?.ApplicationAccess?.SmartClientSecurity;
        }
    }
}
