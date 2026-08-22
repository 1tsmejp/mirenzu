using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace Mirenzu.Windows
{
    /// <summary>Collects the recording settings to push to every camera of a model group.</summary>
    public partial class BulkApplyWindow : Window
    {
        public bool? RecordingEnabled { get; private set; }
        public double? Framerate { get; private set; }
        public bool? KeyframesOnly { get; private set; }
        public int? PrebufferSeconds { get; private set; }

        public BulkApplyWindow(string model, int cameraCount)
        {
            InitializeComponent();
            _header.Text = $"{model} - {cameraCount} camera(s)";
        }

        private void ApplyClicked(object sender, RoutedEventArgs e)
        {
            RecordingEnabled = ThreeState(_recCombo);
            KeyframesOnly = ThreeState(_keyCombo);
            if (double.TryParse(_fpsBox.Text, NumberStyles.Any, CultureInfo.InvariantCulture, out var fps))
                Framerate = fps;
            if (int.TryParse(_prebufferBox.Text, out var prebuffer))
                PrebufferSeconds = prebuffer;
            DialogResult = true;
            Close();
        }

        private static bool? ThreeState(ComboBox combo) =>
            combo.SelectedIndex == 1 ? true : combo.SelectedIndex == 2 ? (bool?)false : null;
    }
}
