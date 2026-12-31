using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace YubiEnroll.UI;

/// <summary>
/// Vector-only equivalents of the approved Passkey Desk action icon set.
/// Source: PasskeyDesk-ActionIcons-SVG (design review, 2026-12-31).
/// The same teal outlines and restrained lime accents are used by the main menu.
/// All geometry is local; no SVG/WebView dependency or external resource loading.
/// </summary>
internal static class RegistrationActionIcons
{
    private static readonly Brush Teal = new SolidColorBrush(Color.FromRgb(11, 83, 111));
    private static readonly Brush Lime = new SolidColorBrush(Color.FromRgb(132, 189, 0));

    internal static Viewbox Create(string name) =>
        new()
        {
            Width = 54,
            Height = 54,
            Stretch = Stretch.Uniform,
            Child = DesignCanvas(name)
        };

    private static Canvas DesignCanvas(string name)
    {
        var art = new Canvas { Width = 64, Height = 64, ClipToBounds = false };
        switch (name)
        {
            case "remove":
                Rect(art, 19, 7, 21, 34, 4.5);
                Circle(art, 29.5, 16, 3);
                Line(art, "M24 41v11h11V41 M26.5 46v3m6-3v3");
                Accent(art, "M49 32v21m-7-7 7 7 7-7");
                break;
            case "insert":
                Rect(art, 19, 17, 21, 34, 4.5);
                Circle(art, 29.5, 26, 3);
                Line(art, "M24 51v9h11v-9M26.5 55v2m6-2v2");
                Accent(art, "M49 34V9m-7 7 7-7 7 7");
                break;
            case "nfc-remove":
                Reader(art, 41, 10, 34, 17);
                Accent(art, "M50 24V9m-6 7 6-7 6 7 M40 29q4-3 8 0");
                break;
            case "nfc-insert":
                Reader(art, 43, 12, 36, 19);
                Accent(art, "M50 10v24m-6-7 6 7 6-7 M39 38q6-5 12 0");
                break;
            case "nfc-touch":
                Rect(art, 8, 43, 40, 13, 3);
                Line(art, "M15 50h11");
                Rect(art, 19, 11, 18, 27, 4);
                Circle(art, 28, 19, 2.5);
                Accent(art, "M40 23q6 5 0 10m5-15q11 10 0 20");
                break;
            case "touch-again":
                Touch(art);
                Accent(art, "m50 10 1.5 4.5L56 16l-4.5 1.5L50 22l-1.5-4.5L44 16l4.5-1.5z");
                break;
            case "touch":
                Touch(art);
                break;
            case "pin":
                Rect(art, 19, 8, 26, 46, 5);
                foreach (var x in new[] { 26.5, 37.5 })
                    foreach (var y in new[] { 20.0, 30.0, 40.0 })
                        Circle(art, x, y, 1.3);
                Accent(art, "m26 47 5 4 8-8");
                break;
            case "check":
                Circle(art, 32, 32, 22);
                Accent(art, "m20 33 8 8 17-19");
                break;
            case "warning":
                Line(art, "M32 9 57 54H7L32 9Z");
                Accent(art, "M32 24v16m0 7v1");
                break;
            case "cloud":
                Entra(art);
                break;
            default:
                // The current main-menu enrollment icon is the visual baseline.
                var key = new Canvas
                {
                    Width = 64, Height = 64,
                    RenderTransform = new RotateTransform(24, 31, 32)
                };
                Rect(key, 21, 8, 22, 36, 5);
                Circle(key, 32, 18, 3.5);
                Line(key, "M26 44v12h12V44m-9 5v4m6-4v4");
                art.Children.Add(key);
                Accent(art, "m14 11 1.5 5L21 18l-5.5 2L14 25l-1.5-5L7 18l5.5-2z");
                break;
        }
        return art;
    }

    private static void Reader(Canvas art, int trayY, int keyY, int keyBottom, int circleY)
    {
        Rect(art, 9, trayY, 38, 13, 3);
        Line(art, $"M15 {trayY + 7}h11");
        Rect(art, 20, keyY, 18, keyBottom - keyY, 4);
        Circle(art, 29, circleY, 2.5);
    }

    private static void Touch(Canvas art)
    {
        Line(art, "M25 51V28a5 5 0 0 1 10 0v12l5-3c2-1 4-1 6 1l5 6c2 2 2 5 0 8l-5 7H29L17 46c-3-3-1-8 3-8l5 4");
        Accent(art, "M21 19c6-7 16-7 22 0m-16-5c3-2 7-2 10 0");
    }

    private static void Rect(Canvas root, double x, double y, double width, double height, double radius)
    {
        var rect = new Rectangle
        {
            Width = width, Height = height, RadiusX = radius, RadiusY = radius,
            Stroke = Teal, StrokeThickness = 2.45,
            StrokeLineJoin = PenLineJoin.Round,
            Fill = Brushes.Transparent
        };
        Canvas.SetLeft(rect, x);
        Canvas.SetTop(rect, y);
        root.Children.Add(rect);
    }

    private static void Circle(Canvas root, double cx, double cy, double r)
    {
        var circle = new Ellipse
        {
            Width = 2 * r, Height = 2 * r, Stroke = Teal, StrokeThickness = 2.45,
            Fill = Brushes.Transparent
        };
        Canvas.SetLeft(circle, cx - r);
        Canvas.SetTop(circle, cy - r);
        root.Children.Add(circle);
    }

    private static void Line(Canvas root, string data) => Stroke(root, data, Teal, 2.45);
    private static void Accent(Canvas root, string data) => Stroke(root, data, Lime, 2.9);

    private static void Stroke(Canvas root, string data, Brush color, double width) =>
        root.Children.Add(new Path
        {
            Data = Geometry.Parse(data),
            Stroke = color,
            StrokeThickness = width,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            Fill = Brushes.Transparent
        });

    // Microsoft Entra is a genuine multicolor product logo, not a generic cloud icon.
    // These are the six filled vector shapes used by the approved mockup.
    private static void Entra(Canvas root)
    {
        var shapes = new Canvas
        {
            Width = 18, Height = 18,
            RenderTransform = new TransformGroup
            {
                Children =
                {
                    new ScaleTransform(3.12, 3.12),
                    new TranslateTransform(4, 4)
                }
            }
        };
        Fill(shapes, "m3.802 14.032c.388.242 1.033.511 1.715.511.621 0 1.198-.18 1.676-.487l1.807-1.129v4.073c-.286 0-.574-.078-.824-.234z", "#225086");
        Fill(shapes, "M7.853 1.507.353 9.967c-.579.654-.428 1.642.323 2.111l3.126 1.954c.388.242 1.033.511 1.715.511.621 0 1.198-.487 1.678-.487L9 12.927l-4.364-2.728L9 5.275V1c-.424 0-.847.169-1.147.507z", "#66DDFF");
        Fill(shapes, "M4.636 10.199 9.001 12.927V5.276Z", "#CBF8FF");
        Fill(shapes, "m17.324 12.078c.751-.469.902-1.457.323-2.111l-4.921-5.551a3.128 3.128 0 0 0-3.616.736L9 5.275l4.365 4.924L9 12.927V17c.287 0 .573-.078.823-.234z", "#074793");
        Fill(shapes, "M9.001 1v4.275l.109-.123a3.127 3.127 0 0 1 3.615-.736l-2.579-2.909C9.847 1.169 9.424 1 9.001 1Z", "#0294E4");
        Fill(shapes, "M13.365 10.199 9.001 5.276v7.65z", "#96BCC2");
        root.Children.Add(shapes);
    }

    private static void Fill(Canvas root, string data, string hexColor) =>
        root.Children.Add(new Path
        {
            Data = Geometry.Parse(data),
            Fill = (Brush)new BrushConverter().ConvertFromString(hexColor)!,
            StrokeThickness = 0
        });
}
