using System.Windows;
using System.Windows.Media;

namespace Switcher.Desktop.Controls;

/// <summary>Small vector symbols drawn at the current display scale.</summary>
public sealed class SymbolIcon : FrameworkElement
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(string), typeof(SymbolIcon), new FrameworkPropertyMetadata("layers", FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ForegroundProperty = DependencyProperty.Register(nameof(Foreground), typeof(Brush), typeof(SymbolIcon), new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender));
    public string Kind { get => (string)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    private static readonly IReadOnlyDictionary<string, Geometry> Symbols = new Dictionary<string, string>
    {
        ["trash"] = "M3 6 H21 M9 6 V3 H15 V6 M5 6 L6 20 Q6 21 8 21 H16 Q18 21 18 20 L19 6 M10 10 V17 M14 10 V17",
        ["pencil"] = "M4 16 L16 4 Q18 2 20 4 Q22 6 20 8 L8 20 L3 21 Z M14 6 L18 10",
        ["user"] = "M16 7 A4 4 0 1 1 8 7 A4 4 0 1 1 16 7 Z M4 21 C4 12 20 12 20 21",
        ["layers"] = "M12 3 L22 8 L12 13 L2 8 Z M2 12 L12 17 L22 12 M2 16 L12 21 L22 16",
        ["code"] = "M8 6 L2 12 L8 18 M16 6 L22 12 L16 18 M14 3 L10 21",
        ["accounts"] = "M13 8 A4 4 0 1 1 5 8 A4 4 0 1 1 13 8 Z M2 20 C2 12 16 12 16 20 M16 4.5 C20 5 20 11 16 11.5 M18 15 C21 16 22 18 22 20",
        ["wrench"] = "M2 12 H6 L9 4 L14 20 L17 12 H22",
        ["log"] = "M3 10 A9 9 0 1 1 4 17 M3 5 V10 H8 M12 7 V12 L16 14",
        ["settings"] = "M3 7 H6 M12 7 H21 M3 17 H12 M18 17 H21 M12 7 A3 3 0 1 1 6 7 A3 3 0 1 1 12 7 Z M18 17 A3 3 0 1 1 12 17 A3 3 0 1 1 18 17 Z",
        ["search"] = "M18 10.5 A7.5 7.5 0 1 1 3 10.5 A7.5 7.5 0 1 1 18 10.5 Z M16 16 L21 21",
        ["plus"] = "M12,4 L12,20 M4,12 L20,12",
        ["chevron"] = "M6,9 L12,15 L18,9",
        ["arrow"] = "M5,12 L19,12 M13,6 L19,12 L13,18",
        ["close"] = "M6,6 L18,18 M18,6 L6,18",
        ["check"] = "M5,12 L10,17 L20,6",
        ["success"] = "M22,12 A10,10 0 1 1 2,12 A10,10 0 1 1 22,12 M7,12 L11,16 L17,8",
        ["info"] = "M22,12 A10,10 0 1 1 2,12 A10,10 0 1 1 22,12 M12,10 L12,17 M12,6 L12,7",
        ["warning"] = "M12,2 L23,21 L1,21 Z M12,8 L12,14 M12,17 L12,18",
        ["refresh"] = "M21,9 A9,9 0 0 0 5,5 L2,8 M2,2 L2,8 L8,8 M3,15 A9,9 0 0 0 19,19 L22,16 M16,16 L22,16 L22,22",
        ["monitor"] = "M3,3 L21,3 Q22,3 22,5 L22,16 Q22,18 20,18 L4,18 Q2,18 2,16 L2,5 Q2,3 3,3 Z M12,18 L12,22 M7,22 L17,22",
        ["terminal"] = "M4,5 L10,11 L4,17 M12,19 L21,19",
        ["folder"] = "M2,6 L2,20 Q2,22 4,22 L20,22 Q22,22 22,20 L22,8 Q22,6 20,6 L11,6 L8,3 L4,3 Q2,3 2,6 Z",
        ["clock"] = "M22,12 A10,10 0 1 1 2,12 A10,10 0 1 1 22,12 M12,5 L12,12 L17,15",
        ["chat"] = "M4 17 Q2 16 2 13 V9 Q2 4 7 4 H17 Q22 4 22 9 V13 Q22 18 17 18 H10 L5 21 V17.5 Z M7 9 H17 M7 13 H13",
        ["cube"] = "M12,2 L22,7 L22,18 L12,23 L2,18 L2,7 Z M2,7 L12,12 L22,7 M12,12 L12,23 M7,4 L17,9",
        ["download"] = "M12,2 L12,16 M6,10 L12,16 L18,10 M3,16 L3,22 L21,22 L21,16",
        ["external"] = "M14,2 L22,2 L22,10 M22,2 L11,13 M10,3 L4,3 Q2,3 2,5 L2,20 Q2,22 4,22 L19,22 Q21,22 21,20 L21,14",
        ["power"] = "M12,1 L12,12 M6,4 A10,10 0 1 0 18,4",
        ["eye"] = "M1,12 Q12,-2 23,12 Q12,26 1,12 Z M16,12 A4,4 0 1 1 8,12 A4,4 0 1 1 16,12",
    }.ToDictionary(pair => pair.Key, pair => Geometry.Parse(pair.Value));

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        var pen = new Pen(Foreground, 1.8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        drawingContext.PushTransform(new ScaleTransform(ActualWidth / 24, ActualHeight / 24));
        drawingContext.DrawGeometry(null, pen, Symbols.GetValueOrDefault(Kind, Symbols["layers"]));
        drawingContext.Pop();
    }
}
