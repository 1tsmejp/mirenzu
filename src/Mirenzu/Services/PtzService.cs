using System;
using System.Collections.Generic;
using System.Linq;
using VideoOS.Platform;
using VideoOS.Platform.Messaging;

namespace Mirenzu.Services
{
    /// <summary>
    /// Sends PTZ control messages for a camera. Standalone environments deliver
    /// these through EnvironmentManager messaging (see the PTZandPresets sample).
    /// </summary>
    public class PtzService
    {
        /// <summary>Single step move; direction is a PTZMoveCommandData string constant.</summary>
        public void Step(FQID cameraFqid, string direction)
        {
            EnvironmentManager.Instance.PostMessage(
                new Message(MessageId.Control.PTZMoveCommand, direction), cameraFqid);
        }

        /// <summary>
        /// Starts a continuous move. Per SDK docs, Pan/Tilt/Zoom are DIRECTIONS and
        /// must be exactly -1, 0 or 1; speed goes in the *Speed fields (0..1).
        /// </summary>
        public void StartContinuous(FQID cameraFqid, int pan, int tilt, int zoom, double speed = 0.6)
        {
            var data = new PTZMoveStartCommandData2
            {
                Pan = Math.Sign(pan),
                Tilt = Math.Sign(tilt),
                Zoom = Math.Sign(zoom),
                PanSpeed = speed,
                TiltSpeed = speed,
                ZoomSpeed = speed
            };
            EnvironmentManager.Instance.PostMessage(
                new Message(MessageId.Control.PTZMoveStartCommand, data), cameraFqid);
        }

        public void StopContinuous(FQID cameraFqid)
        {
            EnvironmentManager.Instance.PostMessage(
                new Message(MessageId.Control.PTZMoveStopCommand), cameraFqid);
        }

        /// <summary>Preset items are children of the camera item.</summary>
        public List<Item> GetPresets(Item camera)
        {
            try
            {
                return camera.GetChildren()
                    .Where(c => c.FQID.Kind == Kind.Preset)
                    .ToList();
            }
            catch (Exception ex)
            {
                App.Log("GetPresets failed: " + ex.Message);
                return new List<Item>();
            }
        }

        public void ActivatePreset(Item preset)
        {
            EnvironmentManager.Instance.PostMessage(
                new Message(MessageId.Control.TriggerCommand), preset.FQID);
        }
    }
}
