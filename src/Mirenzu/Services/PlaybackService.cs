using System;
using VideoOS.Platform;
using VideoOS.Platform.Client;
using VideoOS.Platform.Messaging;

namespace Mirenzu.Services
{
    /// <summary>
    /// Owns one shared playback controller used by every camera tile, so all
    /// tiles scrub and play the same point in time (mirrors VideoViewer2Playback).
    /// </summary>
    public class PlaybackService
    {
        private object _timeReceiver;
        private double _speed;

        public FQID PlaybackControllerFQID { get; private set; }

        public bool IsPlaybackMode { get; private set; }

        /// <summary>Raised (on a worker thread) when the playback cursor time changes.</summary>
        public event Action<DateTime> CurrentTimeChanged;

        public void Initialize()
        {
            PlaybackControllerFQID = ClientControl.Instance.GeneratePlaybackController();
            _timeReceiver = EnvironmentManager.Instance.RegisterReceiver(
                PlaybackTimeChangedHandler,
                new MessageIdFilter(MessageId.SmartClient.PlaybackCurrentTimeIndication));
        }

        public void Shutdown()
        {
            try
            {
                if (_timeReceiver != null)
                    EnvironmentManager.Instance.UnRegisterReceiver(_timeReceiver);
                if (PlaybackControllerFQID != null)
                    ClientControl.Instance.ReleasePlaybackController(PlaybackControllerFQID);
            }
            catch (Exception ex)
            {
                App.Log("Playback shutdown: " + ex.Message);
            }
            PlaybackControllerFQID = null;
        }

        /// <summary>Last playback-cursor time reported by the controller (UTC), if any.</summary>
        public DateTime? LastTimeUtc { get; private set; }

        public void SetPlaybackMode(bool playback)
        {
            IsPlaybackMode = playback;
            _speed = 0;
            EnvironmentManager.Instance.SendMessage(
                new Message(MessageId.System.ModeChangeCommand, playback ? Mode.ClientPlayback : Mode.ClientLive),
                PlaybackControllerFQID);
        }

        /// <summary>
        /// Re-asserts playback mode on the shared controller. The mode command only
        /// affects controls connected at the time it is sent, so this must run every
        /// time the playback grid gains tiles or becomes visible - not just once.
        /// </summary>
        public void EnsurePlaybackMode()
        {
            if (PlaybackControllerFQID == null)
                return;
            IsPlaybackMode = true;
            EnvironmentManager.Instance.SendMessage(
                new Message(MessageId.System.ModeChangeCommand, Mode.ClientPlayback),
                PlaybackControllerFQID);
        }

        public double PlayForward()
        {
            EnsurePlaybackMode();
            _speed = _speed == 0 ? 1.0 : _speed * 2;
            SendPlayback(new PlaybackCommandData { Command = PlaybackData.PlayForward, Speed = _speed });
            return _speed;
        }

        public double PlayReverse()
        {
            EnsurePlaybackMode();
            _speed = _speed == 0 ? 1.0 : _speed * 2;
            SendPlayback(new PlaybackCommandData { Command = PlaybackData.PlayReverse, Speed = _speed });
            return _speed;
        }

        public void Stop()
        {
            EnsurePlaybackMode();
            _speed = 0;
            SendPlayback(new PlaybackCommandData { Command = PlaybackData.PlayStop });
        }

        public void GoTo(DateTime utcTime)
        {
            EnsurePlaybackMode();
            _speed = 0;
            SendPlayback(new PlaybackCommandData { Command = PlaybackData.Goto, DateTime = utcTime });
        }

        private void SendPlayback(PlaybackCommandData data)
        {
            EnvironmentManager.Instance.SendMessage(
                new Message(MessageId.SmartClient.PlaybackCommand, data), PlaybackControllerFQID);
        }

        private object PlaybackTimeChangedHandler(Message message, FQID dest, FQID sender)
        {
            // Only react to our own controller (the built-in controller has sender == null).
            if (sender != null && PlaybackControllerFQID != null &&
                sender.ObjectId == PlaybackControllerFQID.ObjectId &&
                message.Data is DateTime time)
            {
                LastTimeUtc = time;
                CurrentTimeChanged?.Invoke(time);
            }
            return null;
        }
    }
}
