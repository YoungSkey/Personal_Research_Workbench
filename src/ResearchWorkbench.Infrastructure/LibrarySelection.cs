using ResearchWorkbench.Application;
using ResearchWorkbench.Domain;
using Microsoft.Data.Sqlite;

namespace ResearchWorkbench.Infrastructure;

public sealed partial class Library
{
    private const string Pointer="library.txt", PreviousPointer="previous-library.txt", PendingPointer="next-library.json";
    private FileStream? session;
    private sealed record Selection(string Original,string Directory,string LibraryId,string Seal,bool Sample);
    private static string ReadPointer(Locations paths,string name)
    {
        var file=Path.Combine(paths.Home,name);
        if(!File.Exists(file) && name==Pointer)return Locations.ForUser(Path.GetDirectoryName(paths.Home)!,paths.Sample).Library;
        return File.ReadAllText(CheckedFile(paths.Home,name)).Trim();
    }
    private static bool SameDirectory(string a,string b)=>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),StringComparison.OrdinalIgnoreCase);

    private static RestorePreview CheckLive(string path,CancellationToken token)
    {
        var root=FullDirectory(path);
        Check(!File.Exists(Path.Combine(root,"manifest.json")),Failure.UnsafePath);
        var file=CheckedFile(root,"library.db");
        using var db=Connect(file,true);
        var data=InspectDatabase(db,false);
        Check(Number(db,"SELECT count(*) FROM SearchDocument")==data.Counts["Paper"]-data.Trashed);
        Check(Number(db,"SELECT count(*) FROM SearchFts")==data.Counts["Paper"]-data.Trashed);
        CheckFiles(root,data.Files,null,null,token);
        var seal=CopyChecked(root,"library.db",null,token).Sha256;
        return new(root,Summary(root,data,File.GetLastWriteTimeUtc(file)),seal);
    }

    public Task<RestorePreview?> PreviousLibraryAsync(CancellationToken token=default)=>
        Task.Run<RestorePreview?>(()=>
        {
            if(!File.Exists(Path.Combine(Paths.Home,PreviousPointer)))return null;
            var path=FullDirectory(ReadPointer(Paths,PreviousPointer));
            Check(!SameDirectory(path,Paths.Library),Failure.UnsafePath);
            using var other=new Library(Paths with {Library=path});
            return Guard(()=>CheckLive(path,token));
        },token);

    private static void CheckSelection(Locations paths,Selection selection,CancellationToken token)
    {
        Check(paths.Sample==selection.Sample,Failure.LibraryModeMismatch);
        Check(SameDirectory(paths.Library,selection.Original) && !SameDirectory(paths.Library,selection.Directory),Failure.RevisionConflict);
        if(File.Exists(Path.Combine(selection.Directory,".restored")))
        {
            var marker=ReadRecord<Restored>(CheckedFile(selection.Directory,".restored"));
            Check(marker.Sample==paths.Sample,Failure.LibraryModeMismatch);
            Check(marker.LibraryId==selection.LibraryId);
        }
        else
        {
            Check(File.Exists(Path.Combine(paths.Home,PreviousPointer)) &&
                SameDirectory(ReadPointer(paths,PreviousPointer),selection.Directory),Failure.UnsafePath);
        }
        var checkedLibrary=CheckLive(selection.Directory,token);
        Check(checkedLibrary.Seal==selection.Seal && checkedLibrary.Snapshot.LibraryId==selection.LibraryId,Failure.RevisionConflict);
    }

    public Task SelectLibraryAsync(RestorePreview preview,CancellationToken token=default)=>
        WithMaintenanceAsync(()=>
        {
            var target=FullDirectory(preview.Directory);
            Check(SameDirectory(ReadPointer(Paths,Pointer),Paths.Library),Failure.RevisionConflict);
            var request=new Selection(Paths.Library,target,preview.Snapshot.LibraryId,preview.Seal,Paths.Sample);
            using var other=new Library(Paths with {Library=target});
            CheckSelection(Paths,request,token);
            var temp=Path.Combine(Paths.Home,Keys.New()+".tmp");
            try
            {
                WriteRecord(temp,request);
                token.ThrowIfCancellationRequested();
                File.Move(temp,Path.Combine(Paths.Home,PendingPointer),true);
            }
            finally{if(File.Exists(temp))File.Delete(temp);}
            return true;
        },token);

    // Activate only after the verified destination can be opened under an exclusive lease.
    // The original pointer is the fallback until the atomic replace succeeds.
    public static Task<(Library Active,bool Rejected)> OpenConfiguredAsync(Locations defaults,bool allowUpgrade)=>
        Task.Run(()=>
        {
            Directory.CreateDirectory(defaults.Home);
            var home=FullDirectory(defaults.Home);
            FileStream guard;
            try {guard=new FileStream(Path.Combine(home,".session.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
            catch(IOException){throw new WorkbenchException(Failure.LibraryBusy);}
            try
            {
                var result=OpenSelected(defaults,home,allowUpgrade);
                result.Active.session=guard;
                return result;
            }
            catch {guard.Dispose();throw;}
        });

    private static (Library Active,bool Rejected) OpenSelected(Locations defaults,string home,bool allowUpgrade)
    {
            var active=defaults with {Library=ReadPointer(defaults,Pointer)};
            var pending=Path.Combine(home,PendingPointer);
            bool rejected=false;
            if(File.Exists(pending))
            {
                Library? next=null;
                try
                {
                    var selection=ReadRecord<Selection>(CheckedFile(home,PendingPointer));
                    var dir=FullDirectory(selection.Directory);
                    next=new Library(defaults with {Library=dir});
                    CheckSelection(active,selection,default);
                    next.Initialize(false);
                    var pointer=Path.Combine(home,Pointer);
                    if(!File.Exists(pointer))WriteInitialPointer(home,active.Library);
                    var temp=Path.Combine(home,Keys.New()+".tmp");
                    try
                    {
                        File.WriteAllText(temp,dir);
                        File.Replace(temp,pointer,Path.Combine(home,PreviousPointer));
                    }
                    finally{if(File.Exists(temp))File.Delete(temp);}
                    return (next,false);
                }
                catch(Exception ex) when(ex is WorkbenchException or IOException or UnauthorizedAccessException or SqliteException
                    or System.Text.Json.JsonException or InvalidOperationException or ArgumentException or InvalidCastException)
                {
                    next?.Dispose();
                    rejected=true;
                }
                finally{File.Delete(pending);}
            }
            if(File.Exists(Path.Combine(home,Pointer)))CheckedFile(FullDirectory(active.Library),"library.db");
            var library=new Library(active);
            try
            {
                library.Initialize(allowUpgrade);
                var pointer=Path.Combine(home,Pointer);
                if(!active.Sample && !File.Exists(pointer))
                    WriteInitialPointer(home,active.Library);
                return (library,rejected);
            }
            catch {library.Dispose();throw;}
    }

    private static void WriteInitialPointer(string home,string directory)
    {
        var temp=Path.Combine(home,Keys.New()+".tmp");
        try
        {
            File.WriteAllText(temp,directory);
            File.Move(temp,Path.Combine(home,Pointer));
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
}
