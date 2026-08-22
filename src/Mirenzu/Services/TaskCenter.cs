using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Threading;

namespace Mirenzu.Services
{
    public enum AppTaskState { Running, Done, Failed }

    /// <summary>A tracked long-running operation; update from any thread.</summary>
    public class AppTask : INotifyPropertyChanged
    {
        private readonly TaskCenter _owner;
        private string _status;
        private double _progress = -1; // <0 = indeterminate
        private AppTaskState _state = AppTaskState.Running;

        internal AppTask(TaskCenter owner, string title)
        {
            _owner = owner;
            Title = title;
            StartedUtc = DateTime.UtcNow;
        }

        public string Title { get; }
        public DateTime StartedUtc { get; }

        public string Status { get => _status; private set { _status = value; OnPropertyChanged(); } }
        public double Progress { get => _progress; private set { _progress = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasProgress)); } }
        public bool HasProgress => _progress >= 0;
        public AppTaskState State { get => _state; private set { _state = value; OnPropertyChanged(); OnPropertyChanged(nameof(StateBrush)); } }

        public System.Windows.Media.Brush StateBrush =>
            State == AppTaskState.Done ? HealthBrushes.Up :
            State == AppTaskState.Failed ? HealthBrushes.Down : HealthBrushes.Unknown;

        public void Update(string status, double progressPercent = -1)
            => _owner.Marshal(() => { Status = status; Progress = progressPercent; });

        public void Complete(string status = "Done")
            => _owner.Marshal(() => { Status = status; Progress = 100; State = AppTaskState.Done; _owner.RaiseChanged(); });

        public void Fail(string status)
            => _owner.Marshal(() => { Status = status; State = AppTaskState.Failed; _owner.RaiseChanged(); });

        public event PropertyChangedEventHandler PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string n = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    /// <summary>
    /// App-wide activity tracker: every long-running operation (group creation,
    /// bulk config, reports, module installs) registers here so the top bar can
    /// show live progress instead of leaving the user guessing.
    /// </summary>
    public class TaskCenter
    {
        private const int Keep = 20;
        private readonly Dispatcher _dispatcher;

        public ObservableCollection<AppTask> Tasks { get; } = new ObservableCollection<AppTask>();
        public event Action Changed;

        public TaskCenter(Dispatcher dispatcher)
        {
            _dispatcher = dispatcher;
        }

        public int RunningCount => Tasks.Count(t => t.State == AppTaskState.Running);

        public AppTask Start(string title, string status = "Starting...")
        {
            AppTask task = null;
            MarshalSync(() =>
            {
                task = new AppTask(this, title);
                Tasks.Insert(0, task);
                while (Tasks.Count > Keep && Tasks[Tasks.Count - 1].State != AppTaskState.Running)
                    Tasks.RemoveAt(Tasks.Count - 1);
                RaiseChanged();
            });
            task.Update(status);
            return task;
        }

        internal void Marshal(Action action)
        {
            if (_dispatcher.CheckAccess()) action();
            else _dispatcher.BeginInvoke(action);
        }

        private void MarshalSync(Action action)
        {
            if (_dispatcher.CheckAccess()) action();
            else _dispatcher.Invoke(action);
        }

        internal void RaiseChanged() => Changed?.Invoke();
    }
}
