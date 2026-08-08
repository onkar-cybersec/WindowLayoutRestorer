using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;

internal static class GenerateIcon
{
    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

    private static void Main(string[] args)
    {
        if (args.Length != 1) throw new ArgumentException("Expected output icon path.");
        string directory = Path.GetDirectoryName(args[0]);
        if (!Directory.Exists(directory)) Directory.CreateDirectory(directory);

        using (Bitmap bitmap = new Bitmap(64, 64))
        using (Graphics graphics = Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.Clear(Color.Transparent);

            using (GraphicsPath background = RoundedRectangle(new Rectangle(2, 2, 60, 60), 14))
            using (Brush navy = new SolidBrush(Color.FromArgb(15, 23, 42)))
                graphics.FillPath(navy, background);

            using (Pen backWindow = new Pen(Color.FromArgb(96, 165, 250), 5))
            {
                backWindow.LineJoin = LineJoin.Round;
                graphics.DrawRectangle(backWindow, 15, 15, 29, 23);
            }
            using (Pen frontWindow = new Pen(Color.White, 5))
            {
                frontWindow.LineJoin = LineJoin.Round;
                graphics.DrawRectangle(frontWindow, 23, 25, 27, 22);
            }
            using (Pen check = new Pen(Color.FromArgb(52, 211, 153), 5))
            {
                check.StartCap = LineCap.Round;
                check.EndCap = LineCap.Round;
                graphics.DrawLines(check, new[] { new Point(32, 37), new Point(38, 43), new Point(49, 31) });
            }

            IntPtr handle = bitmap.GetHicon();
            try
            {
                using (Icon icon = Icon.FromHandle(handle))
                using (FileStream stream = File.Create(args[0]))
                    icon.Save(stream);
            }
            finally
            {
                DestroyIcon(handle);
            }
        }
    }

    private static GraphicsPath RoundedRectangle(Rectangle rectangle, int radius)
    {
        int diameter = radius * 2;
        GraphicsPath path = new GraphicsPath();
        path.AddArc(rectangle.Left, rectangle.Top, diameter, diameter, 180, 90);
        path.AddArc(rectangle.Right - diameter, rectangle.Top, diameter, diameter, 270, 90);
        path.AddArc(rectangle.Right - diameter, rectangle.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(rectangle.Left, rectangle.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}
