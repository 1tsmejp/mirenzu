using System.Collections.Generic;
using System;

namespace Mirenzu.Models
{
    public class CameraRef
    {
        public Guid Id { get; set; }
        public string Name { get; set; }
    }

    /// <summary>One pane of a saved view: an anchored cell that may span multiple
    /// grid cells and hold an ordered camera rotation.</summary>
    public class PaneDef
    {
        public int Row { get; set; }
        public int Col { get; set; }
        public int RowSpan { get; set; } = 1;
        public int ColSpan { get; set; } = 1;
        public List<CameraRef> Cameras { get; set; } = new List<CameraRef>();
    }

    /// <summary>A saved grid layout ("View"): base grid shape plus panes.
    /// Legacy layouts stored per-index camera lists in Cells; converted on load.</summary>
    public class ViewLayout
    {
        public string Name { get; set; }
        /// <summary>Optional folder path ("Group / Sub"); imported XProtect views keep
        /// their server-side group structure here. Empty/null = ungrouped.</summary>
        public string Group { get; set; }
        /// <summary>Unique identity + display form: "Group / Name" (or just Name).</summary>
        [System.Text.Json.Serialization.JsonIgnore]
        public string DisplayPath => string.IsNullOrWhiteSpace(Group) ? Name : Group + " / " + Name;
        public int Rows { get; set; }
        public int Cols { get; set; }
        public List<PaneDef> Panes { get; set; } = new List<PaneDef>();
        public List<List<CameraRef>> Cells { get; set; } // legacy (pre-2.3), read-only

        /// <summary>Upgrades a legacy Cells layout into Panes form.</summary>
        public void EnsurePanes()
        {
            if (Panes.Count > 0 || Cells == null)
                return;
            for (int i = 0; i < Cells.Count; i++)
            {
                if (Cells[i] == null || Cells[i].Count == 0)
                    continue;
                Panes.Add(new PaneDef
                {
                    Row = Cols > 0 ? i / Cols : 0,
                    Col = Cols > 0 ? i % Cols : 0,
                    Cameras = Cells[i]
                });
            }
        }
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
        public string ThemeName { get; set; } = "Dark";
        public string BrandTitle { get; set; }
        public string BrandLogoPath { get; set; }
        public string HardwareDecoding { get; set; } = "Auto";
        public bool PlaybackWatermark { get; set; } = false;
        public string ExportFolder { get; set; }
        // window placement (restored across launches; groundwork for multi-monitor workspaces)
        public double WindowLeft { get; set; }
        public double WindowTop { get; set; }
        public double WindowWidth { get; set; }
        public double WindowHeight { get; set; }
        public bool WindowMaximized { get; set; }
        // secondary wall windows (the implicit workspace: reopened at launch)
        public List<WallState> Walls { get; set; } = new List<WallState>();
    }

    /// <summary>Placement + content of a secondary wall window.</summary>
    public class WallState
    {
        public double Left { get; set; }
        public double Top { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public bool Fullscreen { get; set; }
        public string ViewName { get; set; }
        /// <summary>Group-path of an XProtect view shown on this wall (reapplied once the
        /// server-side views load after connect); null when a local view or preset is shown.</summary>
        public string XpViewPath { get; set; }
    }
}
