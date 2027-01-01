using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ResearchWorkbench.Desktop;

public partial class MainWindow
{
    private static readonly string[] ImportExtensions=[".pdf",".bib",".bibtex",".ris"];

    private void LibraryDragEnter(object sender,DragEventArgs e)
    {
        if(e.Data.GetDataPresent(DataFormats.FileDrop,false))
            UpdatePdfDragVisual(e,CanPreviewFiles(e.Data),sender==Projects?"拖入课题后进入导入预览":"拖入后进入导入预览");
    }

    private void LibraryDragLeave(object sender,DragEventArgs e)
    {
        HidePdfDragVisual();
    }

    private static bool CanPreviewFiles(IDataObject data)
    {
        if(data.GetData(DataFormats.FileDrop,false) is not string[] files || files.Length==0)return false;
        return files.Any(path=>ImportExtensions.Contains(Path.GetExtension(path),StringComparer.OrdinalIgnoreCase));
    }

    private void UpdatePdfDragVisual(DragEventArgs e,bool accepted,string? message=null)
    {
        if(DragVisualLayer==null || PdfDragCard==null)return;
        var point=e.GetPosition(DragVisualLayer);
        var files=e.Data.GetData(DataFormats.FileDrop,false) as string[] ?? [];
        int count=files.Length==0?1:files.Length;
        PdfDragCount.Text=$"{count} 份文件";
        PdfDragStatus.Text=accepted?(message??"松开后进入导入预览"):"这里只接收 PDF、BibTeX 或 RIS";
        PdfDragCard.SetResourceReference(Border.BorderBrushProperty,accepted?"Link":"Danger");
        PdfDragCard.Visibility=Visibility.Visible;
        PositionDragCard(PdfDragCard,point);
        DragVisualLayer.Visibility=Visibility.Visible;
    }

    private void SetImportDropZoneState(bool over,bool accepted)
    {
        if(ImportDropZone==null)return;
        if(over)
        {
            ImportDropZone.SetResourceReference(Border.BackgroundProperty,accepted?"Selection":"PanelSoft");
            ImportDropZone.SetResourceReference(Border.BorderBrushProperty,accepted?"Link":"Danger");
            ImportDropZone.BorderThickness=new Thickness(2);
        }
        else
        {
            ImportDropZone.SetResourceReference(Border.BackgroundProperty,"PanelSoft");
            ImportDropZone.SetResourceReference(Border.BorderBrushProperty,"Line");
            ImportDropZone.BorderThickness=new Thickness(1);
        }
    }

    private void ShowPaperDragVisual(Point point,int count,string status)
    {
        if(DragVisualLayer==null || PaperDragCard==null)return;
        PaperDragCount.Text=$"{(status.StartsWith("添加",StringComparison.Ordinal)?"添加":"移动")} {count} 篇";
        PaperDragStatus.Text=status;
        PaperDragCard.Visibility=Visibility.Visible;
        PositionDragCard(PaperDragCard,Root.PointFromScreen(PointToScreen(point)));
        DragVisualLayer.Visibility=Visibility.Visible;
    }

    private static void PositionDragCard(Border card,Point point)
    {
        // A full project name can span several lines. Keep the card within the window.
        card.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
        double width=card.DesiredSize.Width;
        double height=card.DesiredSize.Height;
        double availableWidth=card.Parent is Canvas canvas?canvas.ActualWidth:0;
        double availableHeight=card.Parent is Canvas parent?parent.ActualHeight:0;
        Canvas.SetLeft(card,Math.Max(12,Math.Min(Math.Max(12,availableWidth-width-12),point.X+16)));
        Canvas.SetTop(card,Math.Max(12,Math.Min(Math.Max(12,availableHeight-height-12),point.Y+16)));
    }

    private void HidePdfDragVisual()
    {
        if(PdfDragCard==null)return;
        PdfDragCard.Visibility=Visibility.Collapsed;
        UpdateDragVisualLayerVisibility();
    }

    private void HidePaperDragVisual()
    {
        if(PaperDragCard==null)return;
        PaperDragCard.Visibility=Visibility.Collapsed;
        UpdateDragVisualLayerVisibility();
    }

    private void UpdateDragVisualLayerVisibility()
    {
        if(DragVisualLayer==null)return;
        DragVisualLayer.Visibility=PdfDragCard.Visibility==Visibility.Visible || PaperDragCard.Visibility==Visibility.Visible
            ?Visibility.Visible:Visibility.Collapsed;
    }
}
