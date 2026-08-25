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
        /// <summary>Per-camera device security by camera id; null until loaded (permissive).</summary>
        internal Dictionary<Guid, CameraPermissions> Cameras { get; set; }
    }

    /// <summary>The role's device-security flags for one camera. Defaults are permissive:
    /// a camera the fetched configuration does not list keeps every right in the UI
    /// (the server still refuses anything the role lacks).</summary>
    public class CameraPermissions
    {
        internal static readonly CameraPermissions Permissive = new CameraPermissions();
        public bool Live { get; internal set; } = true;
        public bool Playback { get; internal set; } = true;
        public bool ExportAvi { get; internal set; } = true;
        public bool ExportDatabase { get; internal set; } = true;
        public bool BookmarkAdd { get; internal set; } = true;
        public bool Ptz { get; internal set; } = true;
    }

    /// <summary>
    /// Phases 1-2 of docs/PERMISSIONS.md: per-site application gates plus per-camera trims.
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

        /// <summary>Phase 2 (docs/PERMISSIONS.md): per-camera trims. Unknown camera or
        /// still-loading site resolves permissive - the server enforces regardless.</summary>
        private CameraPermissions ForCamera(Item camera)
        {
            if (camera == null)
                return CameraPermissions.Permissive;
            lock (_lock)
            {
                if (!_sites.TryGetValue(camera.FQID.ServerId.Id, out var site) ||
                    !site.Loaded || site.Cameras == null)
                    return CameraPermissions.Permissive;
                return site.Cameras.TryGetValue(camera.FQID.ObjectId, out var cam)
                    ? cam : CameraPermissions.Permissive;
            }
        }

        /// <summary>Playback-style review of this camera (Playback tab, instant replay):
        /// needs the site's Browse right AND the camera's own Browse flag.</summary>
        public bool CanPlayback(Item camera) =>
            ForSite(camera?.FQID.ServerId.Id ?? Guid.Empty).Playback && ForCamera(camera).Playback;

        /// <summary>Any export format allowed (the dialog's format choice is still up to the
        /// server - AVI/MKV map to ExportAvi, database export to ExportDatabase).</summary>
        public bool CanExport(Item camera)
        {
            var cam = ForCamera(camera);
            return cam.ExportAvi || cam.ExportDatabase;
        }

        public bool CanBookmark(Item camera) => ForCamera(camera).BookmarkAdd;
        public bool CanPtz(Item camera) => ForCamera(camera).Ptz;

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
                    var info = ReadConfigurationInfo(siteItem.FQID.ServerId);
                    var security = info?.ApplicationAccess?.SmartClientSecurity;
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
                    perms.Cameras = ReadCameraPermissions(info);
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
                        $"setup={perms.Setup} report={perms.Report} configApi={perms.ConfigApi} " +
                        $"cameras={(perms.Cameras == null ? "n/a" : perms.Cameras.Count.ToString())}");
                Changed?.Invoke();
            });
        }

        /// <summary>Distills IConfigurationInfo.Recorders[].Cameras[].CameraSecurity into
        /// the flags the UI trims on. Null (permissive) when the info has no recorder list.</summary>
        private static Dictionary<Guid, CameraPermissions> ReadCameraPermissions(IConfigurationInfo info)
        {
            if (info?.Recorders == null)
                return null;
            var result = new Dictionary<Guid, CameraPermissions>();
            foreach (var recorder in info.Recorders)
            {
                if (recorder?.Cameras == null)
                    continue;
                foreach (var camera in recorder.Cameras)
                {
                    var security = camera?.CameraSecurity;
                    if (security == null)
                        continue; // no flags sent for this camera - stays permissive
                    result[camera.DeviceId] = new CameraPermissions
                    {
                        Live = security.Live,
                        Playback = security.Browse,
                        ExportAvi = security.ExportAvi,
                        ExportDatabase = security.ExportDatabase,
                        BookmarkAdd = security.BookmarkAdd,
                        Ptz = security.PtzSecurity == null || security.PtzSecurity.ManualControl,
                    };
                }
            }
            return result;
        }

        /// <summary>Reads the login-time ConfigurationInfo (role's Smart Client flags plus
        /// per-camera device security). FindSystemInfo/LoginServer are the only non-public
        /// steps; the result is the public IConfigurationInfo, so this degrades to null
        /// (permissive) if Milestone reshuffles internals.</summary>
        private static IConfigurationInfo ReadConfigurationInfo(ServerId serverId)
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
            return loginServer?.GetType()
                .GetProperty("CorporateSystemInfo", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?
                .GetValue(loginServer) as IConfigurationInfo;
        }
    }
}
