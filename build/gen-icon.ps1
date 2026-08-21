# Generates the MIRENZU aperture icon (blade PNGs packed into app.ico) using compiled C#.
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @"
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

public static class IconGen
{
    static PointF P(double c, double rad, double deg)
    {
        double a = deg * Math.PI / 180.0;
        return new PointF((float)(c + rad * Math.Cos(a)), (float)(c + rad * Math.Sin(a)));
    }

    public static Bitmap Draw(int s)
    {
        var bmp = new Bitmap(s, s);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            double c = s / 2.0, R = 0.47 * s, r = 0.21 * s;
            using (var grad = new LinearGradientBrush(new Point(0, 0), new Point(s, s),
                Color.FromArgb(255, 0x63, 0x66, 0xF1), Color.FromArgb(255, 0x7C, 0x3A, 0xED)))
            {
                for (int i = 0; i < 6; i++)
                {
                    double a = i * 60.0;
                    var pts = new[] { P(c, R, a), P(c, R, a + 46), P(c, r, a + 66), P(c, r, a + 20) };
                    g.FillPolygon(grad, pts);
                }
            }
        }
        return bmp;
    }

    public static void Preview(string path)
    {
        using (var b = Draw(256)) b.Save(path, ImageFormat.Png);
    }

    public static void Pack(string icoPath)
    {
        int[] sizes = { 16, 24, 32, 48, 64, 128, 256 };
        var blobs = new byte[sizes.Length][];
        for (int i = 0; i < sizes.Length; i++)
        {
            using (var b = Draw(sizes[i]))
            using (var ms = new MemoryStream())
            {
                b.Save(ms, ImageFormat.Png);
                blobs[i] = ms.ToArray();
            }
        }
        using (var w = new BinaryWriter(new FileStream(icoPath, FileMode.Create)))
        {
            w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                byte dim = (byte)(sizes[i] >= 256 ? 0 : sizes[i]);
                w.Write(dim); w.Write(dim); w.Write((byte)0); w.Write((byte)0);
                w.Write((ushort)1); w.Write((ushort)32);
                w.Write((uint)blobs[i].Length); w.Write((uint)offset);
                offset += blobs[i].Length;
            }
            for (int i = 0; i < sizes.Length; i++) w.Write(blobs[i]);
        }
    }
}
"@
[IconGen]::Preview('C:\claude\workspace\icon_preview.png')
if ($args.Count -gt 0 -and $args[0] -eq 'pack') {
    [IconGen]::Pack('C:\claude\workspace\multisite-viewer\src\Mirenzu\Assets\app.ico')
    Write-Host "packed app.ico"
}
