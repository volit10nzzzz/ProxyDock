using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

internal static class IconBuilder
{
    static byte[] Draw(int n)
    {
        using (var image = new Bitmap(n,n,PixelFormat.Format32bppArgb))
        using (var g = Graphics.FromImage(image))
        using (var outline = new GraphicsPath())
        using (var back = new LinearGradientBrush(new Point(0,0),new Point(38,38),
                Color.FromArgb(11,144,128),Color.FromArgb(9,93,91)))
        using (var pen = new Pen(Color.White,3.3f))
        using (var accent = new Pen(Color.FromArgb(127,244,216),3f))
        using (var stream = new MemoryStream())
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.ScaleTransform(n/40f,n/40f);
            outline.AddArc(1,1,20,20,180,90);
            outline.AddArc(19,1,20,20,270,90);
            outline.AddArc(19,19,20,20,0,90);
            outline.AddArc(1,19,20,20,90,90);
            outline.CloseFigure();
            g.FillPath(back,outline);
            pen.StartCap = pen.EndCap = accent.StartCap = accent.EndCap = LineCap.Round;
            g.DrawLine(pen,12,31,12,15);
            g.DrawBezier(pen,12,15,12,10,15,9,19,9);
            g.DrawLine(pen,19,9,23,9);
            g.DrawBezier(pen,23,9,33,9,33,23,23,23);
            g.DrawLine(pen,23,23,14,23);
            g.DrawLine(accent,18,16,23,16);
            g.DrawLine(accent,18,30,28,30);
            image.Save(stream,ImageFormat.Png);
            return stream.ToArray();
        }
    }

    public static void Main(string[] args)
    {
        var sizes = new[] { 16,24,32,48,64,128,256 };
        var pngs = new List<byte[]>();
        foreach (int n in sizes) pngs.Add(Draw(n));
        using (var output = new BinaryWriter(File.Create(args[0])))
        {
            output.Write((short)0); output.Write((short)1); output.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i=0;i<sizes.Length;i++)
            {
                output.Write((byte)sizes[i]); output.Write((byte)sizes[i]); output.Write((short)0);
                output.Write((short)1); output.Write((short)32); output.Write(pngs[i].Length);
                output.Write(offset); offset += pngs[i].Length;
            }
            foreach (var png in pngs) output.Write(png);
        }
    }
}
