using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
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
            set { _status = value; OnPropertyChanged(); OnPropertyChanged(nameof(StatusText)); OnPropertyChanged(nameof(StatusBrush)); OnPropertyChanged(nameof(HasError)); }
        }

        public bool HasError => Status == SiteStatus.Failed;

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

        /// <summary>What the sidebar tree renders under this site: child sites first, then cameras.</summary>
        public ObservableCollection<object> TreeItems { get; } = new ObservableCollection<object>();

        /// <summary>Rebuild TreeItems from Children plus prepared group/camera nodes.</summary>
        public void SetTreeChildren(System.Collections.Generic.IEnumerable<object> nodes)
        {
            TreeItems.Clear();
            foreach (var child in Children)
                TreeItems.Add(child);
            foreach (var node in nodes)
                TreeItems.Add(node);
        }

        public event PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>An XProtect (Smart Client) view group in the sidebar tree.</summary>
    public class XpViewGroupViewModel
    {
        public string Name { get; set; }
        public ObservableCollection<object> Items { get; } = new ObservableCollection<object>();
    }

    /// <summary>A server-side XProtect view; double-click fills the wall with its cameras.
    /// Each view position stores candidate GUIDs from its definition (the schema varies
    /// by version, so the first candidate that resolves to a camera wins).</summary>
    public class XpViewViewModel
    {
        public string Name { get; set; }
        public string SiteName { get; set; }
        public System.Collections.Generic.List<System.Collections.Generic.List<System.Guid>> ItemCandidates { get; set; } =
            new System.Collections.Generic.List<System.Collections.Generic.List<System.Guid>>();
    }

    /// <summary>Leaf camera entry in the sidebar site tree; double-click assigns it to the selected tile.</summary>
    public class CameraNodeViewModel
    {
        public string Name { get; set; }
        public Item Item { get; set; }
    }

    /// <summary>Camera-group folder in the sidebar tree (mirrors the item picker's hierarchy).
    /// Double-clicking a group fills the active grid with all cameras beneath it.</summary>
    public class GroupNodeViewModel
    {
        public string Name { get; set; }
        public ObservableCollection<object> Items { get; } = new ObservableCollection<object>();

        public System.Collections.Generic.List<Item> CollectCameras()
        {
            var result = new System.Collections.Generic.List<Item>();
            Collect(Items, result);
            return result;
        }

        private static void Collect(System.Collections.IEnumerable items, System.Collections.Generic.List<Item> result)
        {
            foreach (var entry in items)
            {
                if (entry is CameraNodeViewModel cam && cam.Item != null)
                {
                    if (!result.Any(c => c.FQID.ObjectId == cam.Item.FQID.ObjectId))
                        result.Add(cam.Item);
                }
                else if (entry is GroupNodeViewModel group)
                {
                    Collect(group.Items, result);
                }
            }
        }
    }
}
