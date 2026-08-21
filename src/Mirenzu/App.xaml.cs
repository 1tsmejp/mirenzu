using System;
using System.IO;
using System.Windows;

namespace Mirenzu
{
    public partial class App : Application
    {
        public static readonly string AppDataDir =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Mirenzu");

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            MigrateLegacyAppData();
            Directory.CreateDirectory(AppDataDir);
            DispatcherUnhandledException += (s, args) =>
            {
                Log("Unhandled: " + args.Exception);
                MessageBox.Show(args.Exception.Message, "MIRENZU - Unexpected error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                args.Handled = true;
            };

            VideoOS.Platform.SDK.Environment.Initialize();
            VideoOS.Platform.SDK.UI.Environment.Initialize();
            // keep configuration fresh after login so cameras/streams appear without relogin
            VideoOS.Platform.SDK.Environment.Properties.ConfigurationRefreshIntervalInMs = 5000;
        }

        /// <summary>Carries settings forward from the pre-rebrand "MultiSiteViewer" folder.</summary>
        private static void MigrateLegacyAppData()
        {
            try
            {
                var legacy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MultiSiteViewer");
                if (Directory.Exists(legacy) && !Directory.Exists(AppDataDir))
                    Directory.Move(legacy, AppDataDir);
            }
            catch
            {
                // fall through; app starts with fresh settings
            }
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try
            {
                VideoOS.Platform.SDK.Environment.RemoveAllServers();
            }
            catch (Exception ex)
            {
                Log("Exit cleanup: " + ex.Message);
            }
            base.OnExit(e);
        }

        public static void Log(string message)
        {
            try
            {
                File.AppendAllText(Path.Combine(AppDataDir, "app.log"),
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}");
            }
            catch
            {
                // logging must never take the app down
            }
        }
    }
}
