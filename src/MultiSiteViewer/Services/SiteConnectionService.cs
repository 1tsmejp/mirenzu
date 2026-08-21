using System;
using System.Collections.Generic;
using System.Net;
using System.Security;
using System.Threading.Tasks;
using MultiSiteViewer.Models;
using MultiSiteViewer.ViewModels;
using VideoOS.Platform;

namespace MultiSiteViewer.Services
{
    /// <summary>
    /// Owns the MIP SDK server lifecycle: builds credentials, loads the site item,
    /// registers servers (including federated children per the profile's ChildSiteMode)
    /// and logs in. All network work runs off the UI thread.
    /// </summary>
    public class SiteConnectionService
    {
        // Fixed integration identity reported to XProtect servers.
        private static readonly Guid IntegrationId = new Guid("7c4b28a2-95b6-4a9f-9d3e-0c64a1b7e5d1");
        private const string IntegrationName = "MultiSite Viewer";
        private const string IntegrationVersion = "1.0";
        private const string ManufacturerName = "ohhword";

        public static Uri NormalizeAddress(string address)
        {
            var url = (address ?? "").Trim();
            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                url = "https://" + url;
            }
            return new Uri(url);
        }

        /// <summary>
        /// Connects a site from its stored profile. Never throws: failures come back
        /// as a node with Status == Failed so one bad site can't block the rest.
        /// </summary>
        public Task<SiteNodeViewModel> ConnectAsync(SiteProfile profile)
        {
            return Task.Run(() =>
            {
                var node = new SiteNodeViewModel
                {
                    Name = profile.Address,
                    Profile = profile,
                    Status = SiteStatus.Connecting
                };
                try
                {
                    Uri uri = NormalizeAddress(profile.Address);
                    string authorization = profile.AuthType == SiteAuthType.Basic ? "Basic" : "Negotiate";
                    string username = profile.AuthType == SiteAuthType.CurrentUser ? "" : (profile.Username ?? "");
                    using (SecureString securePassword = ToSecureString(ProfileStore.UnprotectPassword(profile.ProtectedPasswordBase64)))
                    {
                        CredentialCache cc = VideoOS.Platform.Login.Util.BuildCredentialCache(uri, username, securePassword, authorization);
                        Item siteItem = VideoOS.Platform.SDK.Environment.LoadSiteItem(profile.IsSecure, uri, cc);
                        if (siteItem == null)
                        {
                            node.Status = SiteStatus.Failed;
                            node.StatusMessage = "unable to contact server with given credentials";
                            return node;
                        }

                        // All sites (including federated children) must be present in the
                        // credential cache before login, or their content is inaccessible.
                        AddUriToCache(cc, siteItem, profile, securePassword, authorization);

                        bool masterOnly = profile.ChildMode != ChildSiteMode.SdkLoaded;
                        VideoOS.Platform.SDK.Environment.AddServer(profile.IsSecure, siteItem, cc, masterOnly);
                        VideoOS.Platform.SDK.Environment.Login(siteItem.FQID.ServerId.Uri,
                            IntegrationId, IntegrationName, IntegrationVersion, ManufacturerName, masterOnly);

                        node.Item = siteItem;
                        node.Name = siteItem.Name;
                        node.Status = SiteStatus.Connected;

                        if (profile.ChildMode == ChildSiteMode.AppLoaded)
                        {
                            foreach (Item child in siteItem.GetChildren())
                                AddChildSite(node, profile.IsSecure, child, cc);
                        }
                        else if (profile.ChildMode == ChildSiteMode.SdkLoaded)
                        {
                            foreach (Item child in siteItem.GetChildren())
                                AddChildToTreeOnly(node, child);
                        }
                    }
                }
                catch (Exception ex)
                {
                    App.Log($"Connect to {profile.Address} failed: {ex}");
                    node.Status = SiteStatus.Failed;
                    node.StatusMessage = ex.Message;
                }
                return node;
            });
        }

        /// <summary>Quick reachability/credential check used by the Add Site dialog.</summary>
        public Task<Item> TestConnectionAsync(SiteProfile profile)
        {
            return Task.Run(() =>
            {
                Uri uri = NormalizeAddress(profile.Address);
                string authorization = profile.AuthType == SiteAuthType.Basic ? "Basic" : "Negotiate";
                string username = profile.AuthType == SiteAuthType.CurrentUser ? "" : (profile.Username ?? "");
                using (SecureString securePassword = ToSecureString(ProfileStore.UnprotectPassword(profile.ProtectedPasswordBase64)))
                {
                    CredentialCache cc = VideoOS.Platform.Login.Util.BuildCredentialCache(uri, username, securePassword, authorization);
                    return VideoOS.Platform.SDK.Environment.LoadSiteItem(profile.IsSecure, uri, cc);
                }
            });
        }

        /// <summary>Removes this site and everything under it from the SDK configuration.</summary>
        public void Disconnect(SiteNodeViewModel node)
        {
            var items = new List<Item>();
            CollectItems(node, items);
            foreach (var item in items)
            {
                try
                {
                    VideoOS.Platform.SDK.Environment.RemoveServer(item.FQID.ServerId.Id);
                }
                catch (Exception ex)
                {
                    App.Log("RemoveServer failed: " + ex.Message);
                }
            }
        }

        private void AddChildSite(SiteNodeViewModel parentNode, bool isSecure, Item site, CredentialCache cc)
        {
            var childNode = new SiteNodeViewModel { Name = site.Name, Item = site };
            try
            {
                VideoOS.Platform.SDK.Environment.AddServer(isSecure, site, cc, true);
                VideoOS.Platform.SDK.Environment.Login(site.FQID.ServerId.Uri,
                    IntegrationId, IntegrationName, IntegrationVersion, ManufacturerName, true);
                childNode.Status = SiteStatus.Connected;
            }
            catch (Exception ex)
            {
                App.Log($"Child site {site.Name} login failed: {ex.Message}");
                childNode.Status = SiteStatus.Failed;
                childNode.StatusMessage = ex.Message;
            }
            parentNode.Children.Add(childNode);
            foreach (Item grandChild in site.GetChildren())
                AddChildSite(childNode, isSecure, grandChild, cc);
        }

        private void AddChildToTreeOnly(SiteNodeViewModel parentNode, Item site)
        {
            var childNode = new SiteNodeViewModel { Name = site.Name, Item = site, Status = SiteStatus.Connected };
            parentNode.Children.Add(childNode);
            foreach (Item grandChild in site.GetChildren())
                AddChildToTreeOnly(childNode, grandChild);
        }

        private void AddUriToCache(CredentialCache cc, Item item, SiteProfile profile, SecureString securePassword, string authorization)
        {
            if (cc.GetCredential(item.FQID.ServerId.Uri, authorization) == null)
            {
                if (profile.AuthType == SiteAuthType.CurrentUser)
                {
                    cc.Add(item.FQID.ServerId.Uri, authorization, CredentialCache.DefaultNetworkCredentials);
                }
                else
                {
                    string[] parts = (profile.Username ?? "").Split('\\');
                    if (parts.Length == 1)
                        cc.Add(item.FQID.ServerId.Uri, authorization, new NetworkCredential(profile.Username, securePassword));
                    else
                        cc.Add(item.FQID.ServerId.Uri, authorization, new NetworkCredential(parts[1], securePassword, parts[0]));
                }
            }

            if (profile.ChildMode != ChildSiteMode.None)
            {
                foreach (Item child in item.GetChildren())
                    AddUriToCache(cc, child, profile, securePassword, authorization);
            }
        }

        private void CollectItems(SiteNodeViewModel node, List<Item> items)
        {
            if (node.Item != null)
                items.Add(node.Item);
            foreach (var child in node.Children)
                CollectItems(child, items);
        }

        private static SecureString ToSecureString(string value)
        {
            var ss = new SecureString();
            if (value != null)
            {
                foreach (char c in value)
                    ss.AppendChar(c);
            }
            ss.MakeReadOnly();
            return ss;
        }
    }
}
