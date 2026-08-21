using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MultiSiteViewer.Models;

namespace MultiSiteViewer.Services
{
    /// <summary>
    /// Persists site profiles to %APPDATA%\MultiSiteViewer\sites.json.
    /// Passwords are DPAPI-protected with CurrentUser scope, so the file is
    /// only usable by the Windows account that saved it.
    /// </summary>
    public class ProfileStore
    {
        private readonly string _path = Path.Combine(App.AppDataDir, "sites.json");

        public List<SiteProfile> Load()
        {
            try
            {
                if (!File.Exists(_path))
                    return new List<SiteProfile>();
                var json = File.ReadAllText(_path);
                return JsonSerializer.Deserialize<List<SiteProfile>>(json) ?? new List<SiteProfile>();
            }
            catch (Exception ex)
            {
                App.Log("ProfileStore.Load failed, backing up corrupt file: " + ex.Message);
                try { File.Copy(_path, _path + ".bad", overwrite: true); } catch { }
                return new List<SiteProfile>();
            }
        }

        public void Save(IEnumerable<SiteProfile> profiles)
        {
            try
            {
                var json = JsonSerializer.Serialize(profiles, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(_path, json);
            }
            catch (Exception ex)
            {
                App.Log("ProfileStore.Save failed: " + ex.Message);
            }
        }

        public static string ProtectPassword(string plaintext)
        {
            if (string.IsNullOrEmpty(plaintext))
                return null;
            var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(plaintext), null, DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(bytes);
        }

        public static string UnprotectPassword(string base64)
        {
            if (string.IsNullOrEmpty(base64))
                return null;
            try
            {
                var bytes = ProtectedData.Unprotect(Convert.FromBase64String(base64), null, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(bytes);
            }
            catch (Exception ex)
            {
                App.Log("Password unprotect failed (different Windows user?): " + ex.Message);
                return null;
            }
        }
    }
}
