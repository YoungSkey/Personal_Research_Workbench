namespace ResearchWorkbench.Application;

public record PdfBox(double Left,double Bottom,double Right,double Top)
{
    public bool Valid=>Left is >=-1000000 and <1000000 && Bottom is >=-1000000 and <1000000 &&
        Right>Left && Right<=1000000 && Top>Bottom && Top<=1000000;
    public bool Covers(PdfBox other)=>other.Valid && Left<=other.Left && Bottom<=other.Bottom &&
        Right>=other.Right && Top>=other.Top;
}
public record PdfPoint(double X,double Y);
public record PageGeometry(int Version,PdfBox Bounds,PdfBox[] Boxes,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] PdfPoint[]? Ink=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool Bookmark=false)
{
    public bool Valid=>Version==1 && Bounds is {Valid:true} && Boxes is {Length:>0 and <=100}
        && (!Bookmark || Ink==null && Boxes.Length==1)
        && Boxes.All(b=>b!=null && Bounds.Covers(b))
        && (Ink==null || Ink is { Length:>=2 and <=480 } && Boxes.Length==1 &&
            Ink.All(p=>p!=null && p.X>=Boxes[0].Left && p.X<=Boxes[0].Right &&
                p.Y>=Boxes[0].Bottom && p.Y<=Boxes[0].Top));
}
public record MarkInput(string Id,string PaperId,string AttachmentId,Position Location,PageGeometry Geometry,
    string Kind,string Quote,string Comment="",string Color="Gold");
public record Annotation(string Id,string PaperId,string AttachmentId,int PageNo,double Scale,int Rotation,
    string Geometry,string Kind,string Quote,string Comment,string Color,int Revision,int Links)
{
    public bool IsBookmark=>Kind=="Area" && System.Text.Json.JsonSerializer.Deserialize<PageGeometry>(Geometry)?.Bookmark==true;
    public bool IsInk=>Kind=="Area" && System.Text.Json.JsonSerializer.Deserialize<PageGeometry>(Geometry)?.Ink!=null;
    public string Label=>$"第 {PageNo} 页  ·  "+(IsBookmark?"书签":IsInk?"画笔":Kind=="Area"?"区域":"高亮")+(Comment=="" || IsBookmark?"":"  ·  评论");
    public string Content=>string.Join("  ·  ",new[]{Quote,Comment}.Where(s=>s!=""));
}
public record LocalDraft(string Id,string Kind,string? PaperId,int? BaseRevision,string Body,long SavedAt);
public record ExportPlan(string Format,int Count,string[] Warnings,string Text);
public interface IReading
{
    Task<Annotation[]> AnnotationsAsync(string paperId);
    Task AddAnnotationAsync(MarkInput input);
    Task EraseInkAsync(Annotation[] strokes);
    Task ChangeAnnotationAsync(Annotation current,string? comment,string color);
    Task LinkAnnotationAsync(Annotation mark,string original,string updated);
    Task UnlinkAnnotationAsync(Annotation mark);
    Task SaveDraftAsync(LocalDraft draft);
    Task<LocalDraft[]> DraftsAsync();
    Task RemoveDraftAsync(string id,long savedAt);
    Task<int> RebuildSearchAsync(CancellationToken token=default);
    Task<ExportPlan> PrepareExportAsync(string[] ids,string format,CancellationToken token=default);
    Task ExportAsync(ExportPlan plan,string destination,bool overwrite,CancellationToken token=default);
}
