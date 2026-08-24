using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VideoOS.Platform;
using VideoOS.Platform.Data;

namespace Mirenzu.Services
{
    public class ExportRequest
    {
        public List<Item> Cameras { get; set; } = new List<Item>();
        public DateTime StartUtc { get; set; }
        public DateTime EndUtc { get; set; }
        public string Folder { get; set; }
        /// <summary>true = MKV (original codec, no transcode); false = AVI (re-encoded).</summary>
        public bool UseMkv { get; set; } = true;
        public int Width { get; set; } = 1920;
        public int Height { get; set; } = 1080;
        public bool BurnTimestamp { get; set; }
        /// <summary>Burned into AVI exports as an overlay (bottom right); null = none.</summary>
        public string WatermarkText { get; set; }
    }

    /// <summary>
    /// Exports recorded video through the MIP SDK exporters (one file per camera,
    /// sequentially). MKV remuxes the original streams; AVI transcodes and can
    /// burn a timestamp and a user watermark. Progress lands in the TaskCenter.
    /// </summary>
    public static class ExportService
    {
        public static void Run(Workspace workspace, ExportRequest request)
        {
            var task = workspace.TaskCenter.Start("Export video",
                $"{request.Cameras.Count} camera(s), {(request.EndUtc - request.StartUtc).TotalMinutes:0} min window");
            Task.Run(() =>
            {
                var failures = new List<string>();
                int done = 0;
                try
                {
                    Directory.CreateDirectory(request.Folder);
                    foreach (var camera in request.Cameras)
                    {
                        double basePct = done * 100.0 / request.Cameras.Count;
                        try
                        {
                            ExportOne(camera, request, (pct, label) =>
                                task.Update($"{camera.Name}: {label}",
                                    basePct + Math.Max(0, Math.Min(100, pct)) / request.Cameras.Count));
                        }
                        catch (Exception ex)
                        {
                            failures.Add($"{camera.Name}: {ex.Message}");
                            App.Log($"Export {camera.Name}: {ex}");
                        }
                        done++;
                    }
                }
                catch (Exception ex)
                {
                    failures.Add(ex.Message);
                    App.Log("Export: " + ex);
                }
                if (failures.Count == 0)
                    task.Complete($"{done} file(s) in {request.Folder}");
                else
                    task.Fail($"{done - failures.Count} ok, {failures.Count} failed: {failures[0]}");
            });
        }

        private static void ExportOne(Item camera, ExportRequest request, Action<double, string> progress)
        {
            string baseName = Sanitize(camera.Name) + "_" +
                              request.StartUtc.ToLocalTime().ToString("yyyyMMdd-HHmmss");
            if (request.UseMkv)
                ExportMkv(camera, request, baseName, progress);
            else
                ExportAvi(camera, request, baseName, progress);
        }

        private static void ExportMkv(Item camera, ExportRequest request, string baseName,
            Action<double, string> progress)
        {
            var exporter = new MKVExporter
            {
                Path = request.Folder,
                Filename = baseName + ".mkv",
                CameraList = new List<Item> { camera }
            };
            exporter.Init();
            try
            {
                progress(0, "starting...");
                if (!exporter.StartExport(request.StartUtc, request.EndUtc))
                    throw new Exception(FirstNonEmpty(exporter.LastErrorString,
                        "export did not start (no recordings in the selected window?)"));
                // MKV export runs on its own thread; Progress reports 100 once the session ends
                int last = -1;
                while (true)
                {
                    int pct = exporter.Progress;
                    if (pct >= 100)
                        break;
                    if (pct != last)
                    {
                        progress(pct, pct + "%");
                        last = pct;
                    }
                    Thread.Sleep(400);
                }
                if (exporter.LastError != 0)
                    throw new Exception(FirstNonEmpty(exporter.LastErrorString, "error " + exporter.LastError));
                progress(100, "done");
            }
            finally
            {
                try { exporter.EndExport(); } catch (Exception ex) { App.Log("MKV EndExport: " + ex.Message); }
                try { exporter.Close(); } catch { }
            }
        }

        private static void ExportAvi(Item camera, ExportRequest request, string baseName,
            Action<double, string> progress)
        {
            var exporter = new AVIExporter
            {
                Path = request.Folder,
                Filename = baseName + ".avi",
                CameraList = new List<Item> { camera },
                Width = request.Width,
                Height = request.Height,
                FrameRate = 25,
                Timestamp = request.BurnTimestamp
            };
            exporter.Init();
            Bitmap overlay = null;
            try
            {
                if (!string.IsNullOrWhiteSpace(request.WatermarkText))
                {
                    overlay = RenderWatermark(request.WatermarkText);
                    // bottom-right, unscaled (enum values: 2 = bottom / right aligned)
                    if (!exporter.SetOverlayImage(overlay, 2, 2, 1.0, false))
                        App.Log("Export watermark overlay rejected: " + exporter.LastErrorString);
                }
                progress(0, "starting...");
                // AVIExporter.StartExport blocks until the export completes - poll from the side
                bool finished = false;
                var poller = Task.Run(async () =>
                {
                    while (!Volatile.Read(ref finished))
                    {
                        int pct = exporter.Progress;
                        if (pct >= 0 && pct <= 100)
                            progress(pct, pct + "%");
                        await Task.Delay(500);
                    }
                });
                bool ok;
                try { ok = exporter.StartExport(request.StartUtc, request.EndUtc); }
                finally { Volatile.Write(ref finished, true); }
                poller.Wait(2000);
                if (!ok || exporter.LastError != 0)
                    throw new Exception(FirstNonEmpty(exporter.LastErrorString,
                        "export failed (no recordings in the selected window?)"));
                progress(100, "done");
            }
            finally
            {
                try { exporter.EndExport(); } catch (Exception ex) { App.Log("AVI EndExport: " + ex.Message); }
                try { exporter.Close(); } catch { }
                overlay?.Dispose();
            }
        }

        /// <summary>White-on-shadow text bitmap for the burned-in user watermark.</summary>
        private static Bitmap RenderWatermark(string text)
        {
            using (var font = new Font("Segoe UI", 20, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel))
            {
                Size size;
                using (var probe = new Bitmap(1, 1))
                using (var g = Graphics.FromImage(probe))
                    size = g.MeasureString(text, font).ToSize();
                var bitmap = new Bitmap(size.Width + 16, size.Height + 10);
                using (var g = Graphics.FromImage(bitmap))
                {
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                    using (var shadow = new SolidBrush(Color.FromArgb(150, 0, 0, 0)))
                        g.DrawString(text, font, shadow, 9, 6);
                    using (var fill = new SolidBrush(Color.FromArgb(210, 255, 255, 255)))
                        g.DrawString(text, font, fill, 8, 5);
                }
                return bitmap;
            }
        }

        private static string FirstNonEmpty(params string[] values) =>
            values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v) && v.Trim() != ":") ?? "unknown error";

        public static string Sanitize(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var chars = (name ?? "camera").Select(c => invalid.Contains(c) ? '_' : c).ToArray();
            var result = new string(chars).Trim();
            return string.IsNullOrEmpty(result) ? "camera" : result;
        }

        public static string DefaultFolder(Workspace workspace)
        {
            if (!string.IsNullOrWhiteSpace(workspace.Settings.ExportFolder))
                return workspace.Settings.ExportFolder;
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
                "MIRENZU Exports");
        }
    }
}
