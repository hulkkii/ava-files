using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using SkiaSharp;
using ShapePath = Avalonia.Controls.Shapes.Path;

static class ColumnInkChecks
{
    internal static void Check(Window window, Button header, ShapePath arrow)
    {
        // Measure the visible ink. Font ascenders and the Path view box can have different centres
        // even when both controls have the same VerticalAlignment.
        var label = header.GetVisualDescendants().OfType<TextBlock>().Single();
        using var frame = window.CaptureRenderedFrame()!;
        using var png = new MemoryStream();
        frame.Save(png, PngBitmapEncoderOptions.Default);
        png.Position = 0;
        using var pixels = SKBitmap.Decode(png);
        double scale = window.RenderScaling;
        double X(Control control) => control.TranslatePoint(default, window)!.Value.X;
        int backgroundX = (int)Math.Round((X(arrow) - 2) * scale);
        var headerY = header.TranslatePoint(default, window)!.Value.Y;
        var labelMiddle = InkMiddle(label);
        var arrowMiddle = InkMiddle(arrow);
        if (Math.Abs(labelMiddle - arrowMiddle) > 1.5 * scale)
            throw new Exception($"{label.Text} ink centre {labelMiddle}, sort arrow ink centre {arrowMiddle}");

        double InkMiddle(Control control)
        {
            int left = (int)Math.Floor(X(control) * scale);
            int right = (int)Math.Ceiling((X(control) + control.Bounds.Width) * scale);
            int first = int.MaxValue, last = -1;
            for (int y = (int)Math.Ceiling((headerY + 3) * scale); y < (headerY + header.Bounds.Height - 3) * scale; y++)
            {
                var bg = pixels.GetPixel(backgroundX, y);
                for (int x = left; x < right; x++)
                {
                    var color = pixels.GetPixel(x, y);
                    if (Math.Abs(color.Red - bg.Red) + Math.Abs(color.Green - bg.Green) + Math.Abs(color.Blue - bg.Blue) < 160)
                        continue;
                    first = Math.Min(first, y);
                    last = y;
                    break;
                }
            }
            if (last < 0) throw new Exception($"Missing {label.Text} header ink in {control.GetType().Name}");
            return (first + last) / 2.0;
        }
    }
}
