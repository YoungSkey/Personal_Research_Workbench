using System.Text;
using System.Text.RegularExpressions;
using ResearchWorkbench.Application;
using ResearchWorkbench.Domain;

namespace ResearchWorkbench.Infrastructure;

public sealed partial class Library
{
    private static string Flat(string value)=>Regex.Replace(value,@"\s+"," ").Trim();
    private static string EscapeBib(string value)=>Regex.Replace(Flat(value),@"[\\{}#$%&_~^]",m=>m.Value switch
    {
        "\\"=>@"\textbackslash{}","~"=>@"\textasciitilde{}","^"=>@"\textasciicircum{}",
        _=>"\\"+m.Value
    });
    private static string DecodeBib(string value)=>Regex.Replace(value,@"\\text(backslash|asciitilde|asciicircum)\{\}|\\[{}#$%&_]|[{}]",m=>m.Value switch
    {
        @"\textbackslash{}"=>"\\",@"\textasciitilde{}"=>"~",@"\textasciicircum{}"=>"^",
        "{" or "}"=>"",_=>m.Value[1..]
    });

    public Task<ExportPlan> PrepareExportAsync(string[] ids,string format,CancellationToken token=default)=>RunAsync(db=>
    {
        if(ids.Length==0 || format is not ("BibTeX" or "RIS"))throw new WorkbenchException(Failure.InvalidInput);
        var warnings=new List<string>();
        var output=new StringBuilder();
        int n=0;
        foreach(string id in ids.Distinct())
        {
            token.ThrowIfCancellationRequested();
            if(db.Paper.Find(id) is not {DeletedAt:null} p)throw new WorkbenchException(Failure.TargetChanged);
            var c=View(db,p).Fields;
            string[] authors=c.Authors.Split([';','；'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
            var missing=new List<string>();
            if(authors.Length==0)missing.Add("作者");
            if(c.Year==null)missing.Add("年份");
            if(c.Venue=="")missing.Add("刊物");
            if(c.Doi=="")missing.Add("DOI");
            if(missing.Count!=0)warnings.Add($"{n+1}. {c.Title}  ·  缺少{string.Join("、",missing)}");
            n++;
            bool bib=format=="BibTeX";
            void Field(string name,string tag,string value)
            {
                if(string.IsNullOrWhiteSpace(value))return;
                output.AppendLine(bib?"  "+name+" = {"+EscapeBib(value)+"},":tag+"  - "+Flat(value));
            }
            output.AppendLine(bib?"@article{ref"+n+",":"TY  - JOUR");
            Field("title","TI",c.Title);
            if(bib && authors.Length>0)
                output.AppendLine("  author = {"+string.Join(" and ",authors.Select(a=>Regex.IsMatch(a,@"(?i)\band\b")?"{"+EscapeBib(a)+"}":EscapeBib(a)))+"},");
            if(!bib)foreach(var a in authors)Field("author","AU",a);
            Field("year","PY",c.Year?.ToString()??"");
            Field("journal","JO",c.Venue);
            Field("volume","VL",c.Volume);
            Field("number","IS",c.Issue);
            Field("pages","SP",c.Pages);
            Field("doi","DO",c.Doi);
            Field("abstract","AB",c.Abstract);
            output.AppendLine(bib?"}":"ER  -").AppendLine();
        }
        return new ExportPlan(format,n,warnings.ToArray(),output.ToString());
    },false,token);

    public async Task SavePdfCopyAsync(string jobId,string destination,CancellationToken token=default)
    {
        if(!Path.IsPathFullyQualified(destination))throw new WorkbenchException(Failure.UnsafePath);
        string path=Path.GetFullPath(destination);
        string name=Path.GetFileName(path);
        if(!name.EndsWith(".pdf",StringComparison.OrdinalIgnoreCase) || name.Length<=4 ||
            name.IndexOfAny(Path.GetInvalidFileNameChars())>=0 || path.StartsWith(@"\\",StringComparison.Ordinal))
            throw new WorkbenchException(Failure.UnsafePath);
        string dir=Outside(Path.GetDirectoryName(path)!);
        if(File.Exists(path) || Directory.Exists(path) || new FileInfo(path).LinkTarget!=null)
            throw new WorkbenchException(Failure.RevisionConflict);
        var job=await RunAsync(db=>db.TransferJob.Find(jobId),false,token).ConfigureAwait(false);
        var data=job?.State switch
        {
            "Pending"=>await ReadPendingAsync(jobId,token).ConfigureAwait(false),
            "Complete" when job.ResultAttachmentId!=null=>await ReadAsync(job.ResultAttachmentId).ConfigureAwait(false),
            _=>throw new WorkbenchException(Failure.TargetChanged)
        };
        if(Hash(data.Bytes)!=job.ExpectedHash)throw new WorkbenchException(Failure.IntegrityFailed);
        var temp=Path.Combine(dir,".paper-"+Keys.New()+".tmp");
        try
        {
            await using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true))
                await output.WriteAsync(data.Bytes,token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            Outside(dir);
            File.Move(temp,path,false);
        }
        finally {if(File.Exists(temp))File.Delete(temp);}
    }

    public async Task ExportAsync(ExportPlan plan,string destination,bool overwrite,CancellationToken token=default)
    {
        string path=Path.GetFullPath(destination);
        string dir=FullDirectory(Path.GetDirectoryName(path)!);
        if(plan.Count<1 || plan.Format is not ("BibTeX" or "RIS") ||
            !Path.GetExtension(path).Equals(plan.Format=="RIS"?".ris":".bib",StringComparison.OrdinalIgnoreCase) ||
            Below(dir,Paths.Library) || Below(dir,Paths.Home) || File.Exists(Path.Combine(dir,"library.db")) ||
            File.Exists(Path.Combine(dir,"manifest.json")) || new FileInfo(path).LinkTarget!=null)
            throw new WorkbenchException(Failure.UnsafePath);
        if(!overwrite && File.Exists(path))throw new WorkbenchException(Failure.RevisionConflict);
        var temp=Path.Combine(dir,".export-"+Keys.New()+".tmp");
        try
        {
            await using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true))
            {
                await stream.WriteAsync(Encoding.UTF8.GetBytes(plan.Text),token);
                await stream.FlushAsync(token);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp,path,overwrite);
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
}
