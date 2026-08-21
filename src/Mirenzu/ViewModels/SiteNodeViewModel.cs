using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Mirenzu.Models;
using VideoOS.Platform;

namespace Mirenzu.ViewModels
{
    public enum SiteStatus
    {
        Connecting,
        Connected,
        Failed
    }

    public class SiteNodeViewModel : INotifyPropertyChanged
    {
        private string _name;
        private SiteStatus _status;
        private string _statusMessage;

        public string Name
        {
            get => _name;
            set { _name = value; OnPropertyChanged(); }
        }

        public SiteStatus Status
        {
            get => _status;
            set { _status = value; OnPropertyChanged(); OnPropertyChanged(nameof(StatusText)); OnPropertyChanged(nameof(StatusBrush)); }
        }

        public string StatusMessage
        {
            get => _statusMessage;
            set { _statusMessage = value; OnPropertyChanged(); OnPropertyChanged(nameof(StatusText)); }
        }

        public string StatusText =>
            Status == SiteStatus.Connected ? "" :
            Status == SiteStatus.Connecting ? " (connecting...)" :
            " (failed: " + StatusMessage + ")";

        public System.Windows.Media.Brush StatusBrush =>
            Status == SiteStatus.Connected ? Services.HealthBrushes.Up :
            Status == SiteStatus.Failed ? Services.HealthBrushes.Down :
            Services.HealthBrushes.Unknown;

        /// <summary>SDK item for the site; null while connecting or failed.</summary>
        public Item Item { get; set; }

        /// <summary>Profile backing a top-level site node; null for federated children.</summary>
        public SiteProfile Profile { get; set; }

        public ObservableCollection<SiteNodeViewModel> Children { get; } = new ObservableCollection<SiteNodeViewModel>();

        public event PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
