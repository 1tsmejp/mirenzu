using System;
using System.IO;
using System.Windows;

namespace MultiSiteViewer
{
    public partial class App : Application
    {
        public static readonly string AppDataDir =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MultiSiteViewer");

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            Directory.CreateDirectory(AppDataDir);
            DispatcherUnhandledException += (s, args) =>
            {
                Log("Unhandled: " + args.Exception);
                MessageBox.Show(args.Exception.Message, "MultiSite Viewer - Unexpected error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                args.Handled = true;
            };

            VideoOS.Platform.SDK.Environment.Initialize();
            VideoOS.Platform.SDK.UI.Environment.Initialize();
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
