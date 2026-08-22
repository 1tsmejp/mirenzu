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

            // theme: palette dictionary must be merged BEFORE the style dictionary so
            // the styles' StaticResource lookups resolve against the chosen palette
            var settings = new Services.JsonStore<Models.AppSettings>("settings.json").Load();
            string palette;
            switch (settings.ThemeName)
            {
                case "Light": palette = "Light"; break;
                case "Emerald": palette = "Emerald"; break;
                case "Crimson": palette = "Crimson"; break;
                default: palette = "Dark"; break;
            }
            Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
            { Source = new Uri($"pack://application:,,,/Themes/Palettes/{palette}.xaml") });
            Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary
            { Source = new Uri("pack://application:,,,/Themes/Mirenzu.xaml") });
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
            ApplyHardwareDecoding(settings.HardwareDecoding);
        }

        /// <summary>GPU-accelerated decoding for all video tiles (Milestone toolkit option).</summary>
        public static void ApplyHardwareDecoding(string mode)
        {
            try
            {
                string value;
                switch (mode)
                {
                    case "AutoNvidia": value = VideoOS.Platform.EnvironmentOptions.OptionHardwareDecodingModeAutoNvidia; break;
                    case "OnlyNvidia": value = VideoOS.Platform.EnvironmentOptions.OptionHardwareDecodingModeOnlyNvidia; break;
                    case "OnlyIntel": value = VideoOS.Platform.EnvironmentOptions.OptionHardwareDecodingModeOnlyIntel; break;
                    case "Off": value = VideoOS.Platform.EnvironmentOptions.OptionHardwareDecodingModeOff; break;
                    default: value = VideoOS.Platform.EnvironmentOptions.OptionHardwareDecodingModeAuto; break;
                }
                VideoOS.Platform.EnvironmentManager.Instance.EnvironmentOptions[
                    VideoOS.Platform.EnvironmentOptions.HardwareDecodingMode] = value;
                VideoOS.Platform.EnvironmentManager.Instance.FireEnvironmentOptionsChangedEvent();
            }
            catch (Exception ex)
            {
                Log("Hardware decoding option: " + ex.Message);
            }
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
