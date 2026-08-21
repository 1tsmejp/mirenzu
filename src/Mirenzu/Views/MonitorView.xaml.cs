using System.Windows.Controls;
using Mirenzu.Services;

namespace Mirenzu.Views
{
    public partial class MonitorView : UserControl
    {
        private Workspace _workspace;

        public MonitorView()
        {
            InitializeComponent();
        }

        public void Initialize(Workspace workspace)
        {
            _workspace = workspace;
            _siteCards.ItemsSource = workspace.Monitoring.Sites;
            _activityList.ItemsSource = workspace.Monitoring.Activity;
            workspace.Monitoring.Changed += RefreshStats;
            RefreshStats();
        }

        private void RefreshStats()
        {
            Dispatcher.BeginInvoke(new System.Action(() =>
            {
                var m = _workspace.Monitoring;
                _statSites.Text = m.Sites.Count.ToString();
                _statCameras.Text = m.TotalCameras.ToString();
                _statWarnings.Text = m.WarningSites.ToString();
                _statOffline.Text = m.OfflineCameras.ToString();
            }));
        }
    }
}
