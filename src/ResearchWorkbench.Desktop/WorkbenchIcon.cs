using System.Windows.Controls;
using System.Windows.Media;

namespace ResearchWorkbench.Desktop;

// Local paths avoid private-use font glyphs and leave the surrounding text font unchanged.
public sealed class WorkbenchIcon : Control
{
    public static readonly DependencyProperty SymbolProperty=DependencyProperty.Register(nameof(Symbol),typeof(string),
        typeof(WorkbenchIcon),new FrameworkPropertyMetadata(null,FrameworkPropertyMetadataOptions.AffectsRender));
    public string? Symbol {get=>(string?)GetValue(SymbolProperty);set=>SetValue(SymbolProperty,value);}

    private static readonly Dictionary<string,Geometry> Paths=new()
    {
        ["Minus"]=Shape("M3,10 H17"),
        ["Warning"]=Shape("M10,2 L19,18 H1 Z M10,8 V12 M10,15 V15.2"),
        ["Info"]=Shape("M10,2 A8,8 0 1 1 9.99,2Z M10,9 V14 M10,6 V6.2"),
        ["Maximize"]=Shape("M3,3 H17 V17 H3Z"),
        ["Restore"]=Shape("M3,6 H14 V17 H3Z M6,6 V3 H17 V14 H14"),
        ["Close"]=Shape("M4,4 L16,16 M16,4 L4,16"),
        ["Presentation"]=Shape("M2,3 H18 V14 H2Z M6,17 H14 M10,14 V17"),
        ["Play"]=Shape("M5,3 L17,10 L5,17Z"),
        ["Pause"]=Shape("M5,3 H8 V17 H5Z M12,3 H15 V17 H12Z"),
        ["Stop"]=Shape("M4,4 H16 V16 H4Z"),
        ["Monitor"]=Shape("M2,3 H18 V14 H2Z M7,17 H13 M10,14 V17"),
        ["Clock"]=Shape("M10,2 A8,8 0 1 1 9.99,2Z M10,5 V10 L14,12"),
        ["Black"]=Shape("M10,2 A8,8 0 1 1 9.99,2Z"),
        ["Eraser"]=Shape("M3,13 L12,4 Q13,3 14,4 L17,7 Q18,8 17,9 L10,16 H5Z M8,8 L13,13"),
        ["Return"]=Shape("M3,8 L8,3 M3,8 L8,13 M4,8 H12 Q17,8 17,12 V16"),
        ["Globe"]=Shape("M10,1.6 A8.4,8.4 0 1 1 9.99,1.6Z M10,1.6 C4.6,6 4.6,14 10,18.4 C15.4,14 15.4,6 10,1.6Z M2,10 H18"),
        ["Tasks"]=Shape("M2,5 L3,6 L5,3 M8,5 H18 M2,10 L3,11 L5,8 M8,10 H18 M2,15 L3,16 L5,13 M8,15 H18"),
        ["Settings"]=Shape("M8,1.5 H12 L12.5,4 L14,4.8 L16.4,4 L18.4,7.5 L16.5,9 L16.5,11 L18.4,12.5 L16.4,16 L14,15.2 L12.5,16 L12,18.5 H8 L7.5,16 L6,15.2 L3.6,16 L1.6,12.5 L3.5,11 L3.5,9 L1.6,7.5 L3.6,4 L6,4.8 L7.5,4Z M10,7 A3,3 0 1 1 9.99,7Z"),
        ["Library"]=Shape("M2,3 H5 V17 H2Z M8,3 H11 V17 H8Z M13,4 L16,3 L19,16 L16,17Z"),
        ["Trash"]=Shape("M2,5 H18 M7,5 V2.5 H13 V5 M4,6 L5.5,18 H14.5 L16,6 M8,8 V15 M12,8 V15"),
        ["Inbox"]=Shape("M2,4 H18 V16 H2Z M2,10 H7 L8,12 H12 L13,10 H18"),
        ["Recent"]=Shape("M2,8 A8,8 0 1 1 3,14 M2,3 V8 H7 M10,5 V10 L14,12"),
        ["File"]=Shape("M4,2 H12 L17,7 V18 H4Z M12,2 V7 H17"),
        ["Add"]=Shape("M2,10 H18 M10,2 V18"),
        ["More"]=Shape("M3,10 h.5 M9.75,10 h.5 M16.5,10 h.5"),
        ["Check"]=Shape("M2,10 L8,16 L18,4"),
        ["Folder"]=Shape("M2,4 H8 L10,6 H18 V17 H2Z M2,8 H18"),
        ["Collapse"]=Shape("M2,3 H18 V17 H2Z M7,3 V17 M14,7 L11,10 L14,13"),
        ["Menu"]=Shape("M2,5 H18 M2,10 H18 M2,15 H18"),
        ["Find"]=Shape("M8.5,2 A6.5,6.5 0 1 1 8.49,2Z M13.2,13.2 L18,18"),
        ["Filter"]=Shape("M2,3 H18 L12,10 V16 L8,18 V10Z"),
        ["List"]=Shape("M2,5 H4 M2,10 H4 M2,15 H4 M7,5 H18 M7,10 H18 M7,15 H18"),
        ["Pen"]=Shape("M2,18 L3,13.5 L14,2 Q15,1 17,3 Q19,5 18,6 L6.5,17Z M12,4 L16,8"),
        ["Rotate"]=Shape("M3,11 A7,7 0 1 1 10,17 M10,17 L14,13 M10,17 L14,19"),
        ["Previous"]=Shape("M13,3 L6,10 L13,17"),
        ["Next"]=Shape("M7,3 L14,10 L7,17"),
        ["Expand"]=Shape("M2,8 V2 H8 M12,2 H18 V8 M2,12 V18 H8 M12,18 H18 V12"),
        ["Copy"]=Shape("M6,6 H17 V18 H6Z M3,14 V2 H14"),
        ["Back"]=Shape("M3,10 H18 M9,4 L3,10 L9,16"),
        ["Forward"]=Shape("M2,10 H17 M11,4 L17,10 L11,16"),
        ["Refresh"]=Shape("M17,7 A7.5,7.5 0 1 0 17,13 M12,7 H17 V2"),
        ["Star"]=Shape("M10,1 L13,7 L19,8 L14,12 L16,18 L10,15 L4,18 L6,12 L1,8 L7,7Z"),
        ["Pdf"]=Shape("M4,2 H12 L17,7 V10 M4,10 V2 M12,2 V7 H17 M2,10 H18 V16 H2Z M4,16 V18 H16 V16 M5,13 H6 M9,13 H10 M13,13 H15"),
        ["Profile"]=Shape("M10,2 A3.5,3.5 0 1 1 9.99,2Z M3,18 V15 Q3,12 6,12 H14 Q17,12 17,15 V18Z"),
        ["Down"]=Shape("M3,7 L10,14 L17,7"),
    };
    private static Geometry Shape(string data)
    {
        var shape=Geometry.Parse(data);
        shape.Freeze();
        return shape;
    }
    protected override Size MeasureOverride(Size available)=>new(FontSize,FontSize);
    protected override void OnRender(DrawingContext dc)
    {
        if(Symbol==null || !Paths.TryGetValue(Symbol,out var shape))return;
        double scale=Math.Min(ActualWidth,ActualHeight)/20;
        dc.PushTransform(new TranslateTransform((ActualWidth-20*scale)/2,(ActualHeight-20*scale)/2));
        dc.PushTransform(new ScaleTransform(scale,scale));
        dc.DrawGeometry(null,new Pen(Foreground,Symbol=="More"?2.9:1.55)
        {StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round,LineJoin=PenLineJoin.Round},shape);
        dc.Pop();
        dc.Pop();
    }
}
