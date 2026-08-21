using System.Collections.Generic;
using System;

namespace Mirenzu.Models
{
    public class CameraRef
    {
        public Guid Id { get; set; }
        public string Name { get; set; }
    }

    /// <summary>A saved grid layout ("View"): grid shape plus, per cell, an ordered
    /// camera list (more than one camera in a cell = that tile carousels).</summary>
    public class ViewLayout
    {
        public string Name { get; set; }
        public int Rows { get; set; }
        public int Cols { get; set; }
        public List<List<CameraRef>> Cells { get; set; } = new List<List<CameraRef>>();
    }

    public class AppSettings
    {
        public int TileCarouselSeconds { get; set; } = 10;
        public int ViewCarouselSeconds { get; set; } = 30;
        public string StartupViewName { get; set; }
        public bool ShowMotionInActivity { get; set; } = false;
        public int PlaybackDefaultWindowHours { get; set; } = 24;
        public bool LaunchFullscreen { get; set; } = false;
        public bool DiagnosticsOverlay { get; set; } = false;
    }
}
