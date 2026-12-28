using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using ResearchWorkbench.Application;
using ResearchWorkbench.Domain;

namespace ResearchWorkbench.Infrastructure;

public sealed partial class Library
{
    private sealed record Manifest(int Format,int Schema,string ApplicationVersion,DateTimeOffset CreatedAt,
        bool Sample,Inventory Data,ObjectInfo Database);
    private sealed record Restored(bool Sample,string LibraryId);
    private static readonly JsonSerializerOptions Format=new()
    {
        WriteIndented=true,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties=false,RespectRequiredConstructorParameters=true,RespectNullableAnnotations=true
    };
    private static string FullDirectory(string path)
    {
        Check(!string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path),Failure.UnsafePath);
        var dir=new DirectoryInfo(path);
        Check(dir.Exists,Failure.FileMissing);
        for(var d=dir;d!=null;d=d.Parent)
            Check(!d.Attributes.HasFlag(FileAttributes.ReparsePoint),Failure.UnsafePath);
        return Path.TrimEndingDirectorySeparator(dir.FullName);
    }
    private static bool Below(string path,string root)
    {
        var relative=Path.GetRelativePath(root,path);
        return !Path.IsPathRooted(relative) && relative!=".." && !relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal);
    }
    private string Outside(string parent,string? snapshot=null)
    {
        string dir=FullDirectory(parent);
        Check(!Below(dir,Paths.Library) && !Below(dir,Paths.Home) &&
              (snapshot==null || !Below(dir,snapshot)),Failure.UnsafePath);
        for(var ancestor=new DirectoryInfo(dir);ancestor!=null;ancestor=ancestor.Parent)
            Check(!File.Exists(Path.Combine(ancestor.FullName,"manifest.json")) &&
                  !File.Exists(Path.Combine(ancestor.FullName,"library.db")),Failure.UnsafePath);
        return dir;
    }
    private static string CheckedFile(string root,string name)
    {
        // Callers only supply constants and paths derived from validated hex fingerprints.
        var path=Path.GetFullPath(Path.Combine(root,name));
        Check(Below(path,root),Failure.UnsafePath);
        FullDirectory(Path.GetDirectoryName(path)!);
        var info=new FileInfo(path);
        Check(info.Exists,Failure.FileMissing);
        Check(!info.Attributes.HasFlag(FileAttributes.ReparsePoint),Failure.UnsafePath);
        return path;
    }
    private static void Space(string destination,long bytes)
    {
        var drive=new DriveInfo(Path.GetPathRoot(destination)!);
        Check(bytes>=0 && drive.AvailableFreeSpace-16L*1024*1024>=bytes,Failure.StorageFull);
    }
    private static ObjectInfo CopyChecked(string source,string relative,string? destination,CancellationToken token,ObjectInfo? expected=null)
    {
        using var input=new FileStream(CheckedFile(source,relative),FileMode.Open,FileAccess.Read,FileShare.Read);
        if(expected!=null)Check(input.Length==expected.Bytes);
        if(destination!=null)Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        using var output=destination==null?null:new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer=new byte[81920];
        int n;
        while((n=input.Read(buffer))!=0)
        {
            token.ThrowIfCancellationRequested();
            hash.AppendData(buffer,0,n);
            output?.Write(buffer,0,n);
        }
        output?.Flush(true);
        var result=new ObjectInfo(relative,input.Length,Convert.ToHexStringLower(hash.GetHashAndReset()));
        Check(expected==null || result==expected);
        return result;
    }
    private static void CheckFiles(string source,ObjectInfo[] files,string? destination,IProgress<CopyProgress>? progress,CancellationToken token)
    {
        int done=0;
        foreach(var file in files)
        {
            token.ThrowIfCancellationRequested();
            CheckObject(file);
            CopyChecked(source,file.Path,destination==null?null:Path.Combine(destination,file.Path),token,file);
            progress?.Report(new(destination==null?"校验资料":"复制并校验资料",++done,files.Length));
        }
        token.ThrowIfCancellationRequested();
    }
    private static T ReadRecord<T>(string path) where T:class
    {
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        Check(stream.Length is >0 and <=64*1024*1024);
        return JsonSerializer.Deserialize<T>(stream,Format)??throw new WorkbenchException(Failure.IntegrityFailed);
    }
    private static void WriteRecord<T>(string path,T data)
    {
        using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        JsonSerializer.Serialize(stream,data,Format);
        stream.Flush(true);
    }
    private static void SameInventory(Inventory expected,Inventory actual)
    {
        Check(expected.Id==actual.Id && expected.Revision==actual.Revision && expected.Trashed==actual.Trashed &&
              expected.Counts.Count==actual.Counts.Count && actual.Counts.All(kv=>expected.Counts.TryGetValue(kv.Key,out var n) && n==kv.Value)
              && expected.Files.SequenceEqual(actual.Files));
    }
    private static BackupSummary Summary(string root,Inventory data,DateTimeOffset when)=>
        new(root,data.Id,data.Revision,when,checked((int)data.Counts["Paper"])-data.Trashed,data.Trashed,
            checked((int)data.Counts["Attachment"]),data.Files.Length,data.Files.Sum(f=>f.Bytes),
            checked((int)data.Counts["Note"]),checked((int)data.Counts["ReadingPosition"]),
            checked((int)data.Counts.GetValueOrDefault("Annotation")),checked((int)data.Counts.GetValueOrDefault("Draft")),
            checked((int)data.Counts.GetValueOrDefault("PresentationFile")));

    private static T Guard<T>(Func<T> action)
    {
        try{return action();}
        catch(Exception ex) when (ex is JsonException or InvalidCastException or FormatException or OverflowException)
        {throw new WorkbenchException(Failure.IntegrityFailed);}
        catch(SqliteException ex)
        {throw new WorkbenchException(ex.SqliteErrorCode==13?Failure.StorageFull:Failure.IntegrityFailed);}
        catch(IOException ex) when((ex.HResult & 0xffff) is 112 or 39)
        {throw new WorkbenchException(Failure.StorageFull);}
    }

    // Same order as attachment commits and cleanup. Reads of the live library stay available.
    private async Task<T> WithMaintenanceAsync<T>(Func<T> action,CancellationToken token)
    {
        await commit.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await writer.WaitAsync(token).ConfigureAwait(false);
            try{return await Task.Run(()=>Guard(action),token).ConfigureAwait(false);}
            finally{writer.Release();}
        }
        finally{commit.Release();}
    }

    private static T PublishFolder<T>(string parent,string name,Func<string,string,T> write,CancellationToken token)
    {
        string id=Keys.New();
        var temp=Path.Combine(parent,".workbench-"+id+".partial");
        var final=Path.Combine(parent,name+"-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+id[..8]);
        Check(!Path.Exists(temp),Failure.UnsafePath);
        Directory.CreateDirectory(temp);
        try
        {
            var report=write(temp,final);
            token.ThrowIfCancellationRequested();
            Directory.Move(temp,final);
            return report;
        }
        finally
        {
            if(Directory.Exists(temp) && FullDirectory(temp)==temp && Below(temp,parent))
                Directory.Delete(temp,true);
        }
    }

    public Task<BackupSummary> BackupAsync(string parent,IProgress<CopyProgress>? progress=null,CancellationToken token=default)=>
        WithMaintenanceAsync(()=>
        {
            var target=Outside(parent);
            FullDirectory(Paths.Library);
            Space(target,new FileInfo(Inside("library.db")).Length);
            return PublishFolder(target,"备份",(temp,final)=>
            {
                progress?.Report(new("保存一致性快照",0,0));
                Snapshot(Path.Combine(temp,"library.db"),token);
                Inventory data;
                using(var db=Connect(Path.Combine(temp,"library.db"),true))data=InspectDatabase(db,true);
                Check(data.Id==LibraryId);
                Space(temp,data.Files.Sum(x=>x.Bytes));
                Checkpoint?.Invoke("backup-locked");
                CheckFiles(Paths.Library,data.Files,temp,progress,token);
                var database=CopyChecked(temp,"library.db",null,token);
                var manifest=new Manifest(1,Version,typeof(Library).Assembly.GetName().Version!.ToString(3),
                    DateTimeOffset.UtcNow,Paths.Sample,data,database);
                WriteRecord(Path.Combine(temp,"manifest.json"),manifest);
                progress?.Report(new("复核备份",0,0));
                return ReadBackup(temp,null,progress,token) with {Directory=final};
            },token);
        },token);

    private BackupSummary ReadBackup(string root,string? restore,IProgress<CopyProgress>? progress,CancellationToken token)
    {
        var m=ReadRecord<Manifest>(CheckedFile(root,"manifest.json"));
        Check(m.Format<=1 && m.Schema<=Version,Failure.SchemaTooNew);
        Check(m.Format==1 && m.Schema is 3 or 4 or 5 or Version && m.Database.Path=="library.db" && m.Database.Bytes>0);
        Check(System.Version.TryParse(m.ApplicationVersion,out _) && m.CreatedAt!=default);
        if(restore!=null)Check(m.Sample==Paths.Sample,Failure.LibraryModeMismatch);
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var file in m.Data.Files)
        {
            if(file==null)throw new WorkbenchException(Failure.IntegrityFailed);
            CheckObject(file);
            Check(seen.Add(file.Path),Failure.UnsafePath);
        }
        progress?.Report(new("校验清单与数据库",0,0));
        if(restore!=null)Space(restore,checked(m.Database.Bytes*2+m.Data.Files.Sum(x=>x.Bytes)));
        // Validate a private copy. Never open the chosen directory's journal or WAL.
        string scratch=Path.Combine(restore??Path.GetTempPath(),"check-"+Keys.New()+".db");
        try
        {
            CopyChecked(root,"library.db",scratch,token,m.Database);
            using var db=Connect(scratch,true);
            Execute(db,"PRAGMA trusted_schema=OFF");
            var data=InspectDatabase(db,true,m.Schema);
            SameInventory(m.Data,data);
            CheckFiles(root,data.Files,restore,progress,token);
            if(restore!=null)
            {
                progress?.Report(new("重建本地检索",0,0));
                ProjectDatabase(db,Path.Combine(restore,"library.db"),true,token,m.Schema);
                Directory.CreateDirectory(Path.Combine(restore,"objects"));
                Directory.CreateDirectory(Path.Combine(restore,"staging"));
                using var rebuilt=Connect(Path.Combine(restore,"library.db"),true);
                foreach(var name in Tables(Version).Except(Tables(m.Schema)))data.Counts.Add(name,0);
                SameInventory(data,InspectDatabase(rebuilt,false));
                CheckFiles(restore,data.Files,null,progress,token);
            }
            return Summary(root,data,m.CreatedAt);
        }
        finally{if(File.Exists(scratch))File.Delete(scratch);}
    }

    public Task<BackupSummary> VerifyBackupAsync(string snapshot,IProgress<CopyProgress>? progress=null,CancellationToken token=default)=>
        Task.Run(()=>Guard(()=>ReadBackup(FullDirectory(snapshot),null,progress,token)),token);

    public Task<RestorePreview> RestoreAsync(string snapshot,string parent,IProgress<CopyProgress>? progress=null,CancellationToken token=default)=>
        Task.Run(()=>Guard(()=>
        {
            var root=FullDirectory(snapshot);
            Check(!Below(root,Paths.Library),Failure.UnsafePath);
            return PublishFolder(Outside(parent,root),"恢复库",(temp,final)=>
            {
                var summary=ReadBackup(root,temp,progress,token);
                WriteRecord(Path.Combine(temp,".restored"),new Restored(Paths.Sample,summary.LibraryId));
                var seal=CopyChecked(temp,"library.db",null,token).Sha256;
                return new RestorePreview(final,summary,seal);
            },token);
        }),token);
}
