# Permission gating in MIRENZU — design

Goal: MIRENZU should honor the permissions already defined in Management Client
(roles → Overall Security / device security), so that a user whose role cannot
use playback or export never sees those controls, and Reports / Tweak /
Administration are admin-only. Access-based enumeration: what you cannot use,
you do not see.

## Ground truth: what the servers already give us

Everything below was verified against MIP SDK 26.1.2 (the assemblies MIRENZU
ships with). The XProtect **server already enforces all of this** — camera
enumeration is security-trimmed, export calls throw `NotAuthorizedMIPException`,
Config API writes are rejected. Client-side gating is therefore a *UX honesty*
layer, not the security boundary. That is the right posture: even a modified
client cannot exceed the role's rights.

### 1. Per-site application gates (role's Smart Client rights)

`ServerCommandService.GetConfiguration(token)` → `ConfigurationInfo` (public
proxy: `VideoOS.Platform.SDK.Proxy.Server.ServerCommandService`, or the WCF
client `VideoOS.Common.Proxy.Server.WCF.ServerCommandServiceClient` at
`ManagementServer/ServerCommandService.svc`, built with
`ManagementServerWcfHelper.GetBinding/GetEndpointAddress`; token from
`LoginSettingsCache.GetLoginSettings(serverId).Token`):

```
ConfigurationInfo.ApplicationAccess.SmartClientSecurity:
    SmartClientLive     — may view live video at all
    SmartClientBrowse   — may use playback ("browse")
    SmartClientSetup    — may enter setup mode
    SmartClientReport   — may create reports/print
```

These are exactly the role's "Smart Client" Overall Security flags that
Management Client pushes.

### 2. Per-camera device security

The same `ConfigurationInfo` carries per-device security
(`CameraInfo.CameraSecurity`, also via `GetConfigurationRecorders` /
`GetConfigurationHardware` for scoped fetches):

```
Live, Browse, GetSequences,
ExportAvi, ExportJpeg, ExportDatabase,
BookmarkView/Add/Edit/Delete,
StartRecording, RetrieveEdgeRecordings,
Retention*, SmartSearch,
PtzSecurity { ManagePresets, ManagePatrollingProfiles, ... }
```

### 3. Admin capability (Config API)

There is no single "IsAdmin" flag. Tweak and the Administration panel run on
the Configuration API, which non-admin roles cannot read. The reliable probe is
a cheap read at connect time:

```csharp
try { var _ = new ManagementServer(siteFqid).RecordingServerFolder.RecordingServers.Count; ConfigApi = true; }
catch (NotAuthorizedMIPException) { ConfigApi = false; }
```

(Reports via MilestonePSTools has the same requirement — the module talks to
the Config API — so `ConfigApi` gates Reports too, with `SmartClientReport` as
an additional signal for report-style features.)

## Proposed model

New `Services/PermissionService`, loaded per site in the background right after
login (and refreshed on reconnect):

```csharp
class SitePermissions {
    bool Live, Playback, Setup, Report;   // SmartClientSecurity
    bool ConfigApi;                       // admin probe
    Dictionary<Guid, CameraPermissions> Cameras;  // per-camera flags
    bool Loaded;                          // false until fetch completes
}
class CameraPermissions { bool Live, Playback, ExportAvi, ExportDb, BookmarkAdd, Ptz, ... }

PermissionService {
    SitePermissions ForSite(ServerId id);
    bool AnySiteAllows(Feature f);                 // tab-level gating
    bool CanPlayback(Item cam); bool CanExport(Item cam); ...
    event Changed;                                  // UI re-evaluates when loads complete
}
```

**Multi-site policy** (MIRENZU spans sites with different roles):
- A tab is visible if **any** connected site grants the feature.
- Per-camera actions always check that camera's own site + device flags.
- Site subtrees without a right are trimmed inside the feature (e.g. the Tweak
  tree only lists sites where `ConfigApi` is true).

**Failure policy**: if `GetConfiguration` cannot be fetched (very old server,
transient error), default that site to *permissive* and log — the server still
enforces, so nothing is actually exposed; we only lose the trimming. A
`StrictPermissions` setting can flip the default to deny for hardened
deployments.

## What gets gated where

| Feature | Gate |
|---|---|
| Playback tab, instant replay, open-in-playback chip | `SmartClientBrowse` (tab: any site; per tile: camera `Browse`) |
| Export button + dialog | camera `ExportAvi`/`ExportDatabase` (dialog lists only exportable cameras; button hidden if none) |
| Bookmarks (tile + playback bar) | camera `BookmarkAdd` |
| PTZ controls | camera `PtzSecurity` (today: driver `PTZ` property only) |
| Reports tab | `ConfigApi` (+ `SmartClientReport`) |
| Tweak Cameras + bulk | `ConfigApi`, per site |
| Tweak Administration | `ConfigApi` on the selected site |
| Camera tree / palette | already server-trimmed; additionally hide cameras lacking `Live` |
| XProtect views | already user-scoped since v2.10 (`GetViewGroups` is permission-filtered) |

UI affordance: hidden, not disabled, per access-based enumeration — with one
exception: the tab strip shows a padlock tooltip in the transition period so
admins understand why a user reports "no Playback tab".

## Phasing

1. **Phase 1 — service + tab gating** *(shipped in v2.12)*: PermissionService
   with the `GetConfiguration` fetch and Config API probe; hide Playback /
   Reports / Tweak / Administration tabs accordingly. Low risk, immediately
   delivers "non-admins never see Tweak/Reports".
2. **Phase 2 — per-camera trimming** *(shipped in v2.13)*: tile hover buttons
   (replay, open-in-playback, bookmark, PTZ — including the in-video mouse PTZ
   and the PTZ side panel), export dialog camera list + toolbar button,
   playback-bar bookmark button. Flags come from the same login-time
   `ConfigurationInfo` (`Recorders[].Cameras[].CameraSecurity`), so no extra
   server calls.
3. **Phase 3 — polish**: permission viewer in Administration ("what can this
   login do per site"), padlock badges, `StrictPermissions` setting.

## Open questions to verify on a real site

- OAuth-era servers (2021 R2+) route ServerCommandService through
  `ServerCommandServiceOAuth.svc`; the WCF helper supports both bindings, but
  the token handshake needs a live test before Phase 1 ships.
- Whether `SmartClientSetup` should gate anything in MIRENZU (we have no setup
  mode; it may map best to the Tweak tab as a *second* signal besides the
  Config API probe).
- Federated child sites: confirm `GetConfiguration` reflects the effective
  role on each child when logged in via the parent.
