using Microsoft.EntityFrameworkCore;
using ResearchWorkbench.Application;
using ResearchWorkbench.Domain;
using System.Text.RegularExpressions;

namespace ResearchWorkbench.Infrastructure;

public sealed partial class Library
{
    private sealed record CopyRow(string Id,string Title,string Sha256,long ByteLength,string? ProjectId);
    private sealed record VisibleFile(string Name,string Hash,long Stamp);
    private sealed record FolderIndex(string Library,string[] Owned,VisibleFile[] Files);
    private static readonly StringComparer FolderComparer=StringComparer.OrdinalIgnoreCase;
    private static string SafeName(string name,int limit)
    {
        var invalid=Path.GetInvalidFileNameChars();
        string clean=new string(name.Select(c=>invalid.Contains(c)?'_':c).ToArray()).Trim().TrimEnd(' ','.');
        if(clean.Length>limit)clean=clean[..(char.IsHighSurrogate(clean[limit-1])?limit-1:limit)].TrimEnd(' ','.');
        if(clean=="" || clean.StartsWith('.') || Regex.IsMatch(clean,@"^(con|aux|prn|nul|com[0-9]|lpt[0-9])(\.|$)",RegexOptions.IgnoreCase))
            clean="_"+clean;
        return clean;
    }

    public Task<int> SyncFoldersAsync(CancellationToken token=default)=>
        WithMaintenanceAsync(()=>SyncFolders(token),token);

    // Only generated copies are reconciled. Never write changes back into the immutable object store.
    private int SyncFolders(CancellationToken token)
    {
        FullDirectory(Paths.Library);
        using var db=new Catalog(connection);
        var libraryId=db.LibraryInfo.Single().LibraryId;
        var index=Inside(".paper-folders.json");
        var previous=File.Exists(index)?ReadRecord<FolderIndex>(index):new FolderIndex(libraryId,[],[]);
        Check(previous.Library==libraryId);
        var existing=previous.Files.ToDictionary(x=>x.Name,FolderComparer);
        var owned=previous.Owned.ToHashSet(FolderComparer);
        var used=new HashSet<string>(FolderComparer){"objects","staging","收件箱","library.db"};
        var folders=new Dictionary<string,string>();
        var projects=db.Project.AsNoTracking().OrderBy(x=>x.Id).ToDictionary(x=>x.Id);
        string Folder(string id)
        {
            var chain=new Stack<Project>();
            for(string? key=id;key!=null && !folders.ContainsKey(key);)
            {
                if(!projects.TryGetValue(key,out var p) || chain.Count>=projects.Count)
                    throw new WorkbenchException(Failure.IntegrityFailed);
                chain.Push(p);
                key=p.ParentId;
            }
            while(chain.TryPop(out var p))
            {
                var prefix=p.ParentId==null?"":folders[p.ParentId]+"/";
                string stem=prefix+SafeName(p.Name,75),relative=stem;
                for(int suffix=2;!used.Add(relative) || File.Exists(Inside(relative));suffix++)
                    relative=stem+" ("+suffix+")";
                folders.Add(p.Id,relative);
            }
            return folders[id];
        }
        foreach(var id in projects.Keys)Folder(id);
        var dirs=folders.Values.Append("收件箱").ToHashSet(FolderComparer);
        var created=new HashSet<string>(FolderComparer);
        foreach(var dir in dirs.OrderBy(s=>s.Length))
        {
            token.ThrowIfCancellationRequested();
            var path=Inside(dir);
            if(!Directory.Exists(path)){Directory.CreateDirectory(path);created.Add(dir);}
            else if(owned.Contains(dir))created.Add(dir);
        }

        var rows=db.Database.SqlQuery<CopyRow>($"""
            SELECT a.Id,p.Title,f.Sha256,f.ByteLength,pp.ProjectId
            FROM Attachment a JOIN FileObject f ON a.FileObjectId=f.Id JOIN Paper p ON a.PaperId=p.Id
            LEFT JOIN PaperProject pp ON p.Id=pp.PaperId WHERE p.DeletedAt IS NULL ORDER BY a.Id,pp.ProjectId
            """).ToArray();
        var next=new List<VisibleFile>();
        var keep=new HashSet<string>(FolderComparer);
        var unsynced=0;
        foreach(var row in rows)
        {
            token.ThrowIfCancellationRequested();
            Check(ValidHash(row.Sha256) && Guid.TryParse(row.Id,out _));
            string dir=row.ProjectId==null?"收件箱":folders[row.ProjectId];
            string stem=dir+"/"+SafeName(row.Title,100)+" ["+row.Id[..8]+"]";
            try
            {
                for(int n=1;;n++)
                {
                    string name=stem+(n==1?"":" ("+n+")")+".pdf";
                    string path=Inside(name);
                    if(keep.Contains(name) || Directory.Exists(path))continue;
                    var info=new FileInfo(path);
                    if(info.Exists)
                    {
                        if(!existing.TryGetValue(name,out var old) || old.Hash!=row.Sha256 || info.Length!=row.ByteLength ||
                            (info.LastWriteTimeUtc.Ticks!=old.Stamp && CopyChecked(Paths.Library,name,null,token).Sha256!=old.Hash))
                            continue;
                    }
                    else
                    {
                        Space(Paths.Library,row.ByteLength);
                        var temp=Inside("staging/"+Keys.New()+".partial");
                        try
                        {
                            string source=ObjectPath(row.Sha256);
                            CopyChecked(Paths.Library,source,temp,token,new(source,row.ByteLength,row.Sha256));
                            File.Move(temp,Inside(name));
                            info.Refresh();
                        }
                        finally{if(File.Exists(temp))File.Delete(temp);}
                    }
                    keep.Add(name);
                    next.Add(new(name,row.Sha256,info.LastWriteTimeUtc.Ticks));
                    break;
                }
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or WorkbenchException)
            {
                // Retain the prior copy if replacement could not be published.
                unsynced++;
            }
        }
        static bool Managed(string path)=>path.Split('/').All(s=>s.Length>0 && s==SafeName(s,180)) &&
            !new[]{"objects","staging"}.Contains(path.Split('/')[0],FolderComparer);
        foreach(var file in previous.Files.Where(f=>!keep.Contains(f.Name)))
        {
            Check(Managed(file.Name) && Regex.IsMatch(file.Name,@"\[[0-9a-fA-F]{8}\]( \([0-9]+\))?\.pdf$") && ValidHash(file.Hash),Failure.UnsafePath);
            try
            {
                string path=Inside(file.Name);
                if(!File.Exists(path))continue;
                if(unsynced>0){next.Add(file);continue;}
                if(CopyChecked(Paths.Library,file.Name,null,default).Sha256==file.Hash)File.Delete(path);
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){next.Add(file);unsynced++;}
        }
        foreach(var dir in owned.Where(x=>!dirs.Contains(x)).OrderByDescending(x=>x.Length))
        {
            Check(Managed(dir),Failure.UnsafePath);
            var path=Inside(dir);
            try
            {
                if(Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any())Directory.Delete(path);
                else if(unsynced>0 && Directory.Exists(path))created.Add(dir);
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){created.Add(dir);unsynced++;}
        }
        if(!File.Exists(index) || !created.SetEquals(owned) || !next.SequenceEqual(previous.Files))
        {
            var temp=Inside("staging/"+Keys.New()+".partial");
            try {WriteRecord(temp,new FolderIndex(libraryId,created.ToArray(),next.ToArray()));File.Move(temp,index,true);}
            finally {if(File.Exists(temp))File.Delete(temp);}
        }
        if(unsynced>0)throw new WorkbenchException(Failure.WriteFailed);
        return next.Count;
    }

    public Task<RestorePreview> CopyLibraryAsync(string parent,IProgress<CopyProgress>? progress=null,CancellationToken token=default)=>
        WithMaintenanceAsync(()=>
        {
            string outside=Outside(parent);
            using var source=Connect(Inside("library.db"),true);
            Check(Number(source,"SELECT count(*) FROM TransferJob WHERE State NOT IN ('Complete','Cancelled','Failed')")==0,Failure.LibraryBusy);
            var inventory=InspectDatabase(source,false);
            Space(outside,checked(new FileInfo(Inside("library.db")).Length+inventory.Files.Sum(x=>x.Bytes)));
            return PublishFolder(outside,"文献库",(temp,final)=>
            {
                using(var copy=Connect(Path.Combine(temp,"library.db")))source.BackupDatabase(copy);
                Directory.CreateDirectory(Path.Combine(temp,"objects"));
                Directory.CreateDirectory(Path.Combine(temp,"staging"));
                CheckFiles(Paths.Library,inventory.Files,temp,progress,token);
                progress?.Report(new("生成课题目录",0,0));
                using(var target=new Library(Paths with {Library=temp}))target.SyncFolders(token);
                WriteRecord(Path.Combine(temp,".restored"),new Restored(Paths.Sample,LibraryId));
                var preview=CheckLive(temp,token);
                Check(preview.Snapshot.LibraryId==LibraryId && preview.Snapshot.Revision==inventory.Revision);
                return preview with {Directory=final,Snapshot=Summary(final,inventory,DateTimeOffset.UtcNow)};
            },token);
        },token);
}
