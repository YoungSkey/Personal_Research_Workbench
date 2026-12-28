using System.IO.Compression;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using ResearchWorkbench.Application;
using ResearchWorkbench.Domain;

namespace ResearchWorkbench.Infrastructure;

public sealed partial class Library
{
    private const long PresentationLimit=512L*1024*1024;
    private static string PresentationRelative(string hash,string format)=>$".presentations/{hash}.{format}";
    private static PresentationFileView PresentationView(PresentationRow p)=>new(p.Id,p.Title,p.OriginalName,p.Format,
        p.Bytes,p.Sha256,p.CategoryId,p.CreatedAt,p.LastPlayedAt,p.Slides,p.DeletedAt!=null,p.DeletedAt);
    private static PresentationRow RequirePresentation(Catalog db,string id)=>
        db.PresentationFile.SingleOrDefault(p=>p.Id==id)??throw new WorkbenchException(Failure.FileMissing);
    private static void PresentationCategoryExists(Catalog db,string? id)=>
        Check(id==null || db.PresentationCategory.Any(c=>c.Id==id),Failure.TargetChanged);
    private static string PresentationName(string name,int max)
    {
        name=name.Trim();
        Check(name.Length>0 && name.Length<=max && !name.Any(char.IsControl),Failure.InvalidInput);
        return name;
    }

    public Task<PresentationCategoryRef[]> PresentationCategoriesAsync()=>RunAsync(db=>
        db.PresentationCategory.OrderBy(c=>c.Name).Select(c=>new PresentationCategoryRef(c.Id,c.Name)).ToArray(),false);
    public Task<PresentationCategoryRef> CreatePresentationCategoryAsync(string name)=>RunAsync(db=>
    {
        name=PresentationName(name,120);
        var existing=db.PresentationCategory.SingleOrDefault(c=>c.Name==name);
        if(existing!=null)return new PresentationCategoryRef(existing.Id,existing.Name);
        var row=new PresentationCategoryRow{Id=Keys.New(),Name=name};
        db.PresentationCategory.Add(row);
        db.LibraryInfo.Single().DataRevision++;
        return new PresentationCategoryRef(row.Id,row.Name);
    },true);
    public Task<PresentationFileView[]> PresentationsAsync(bool trash=false)=>RunAsync(db=>
        db.PresentationFile.Where(p=>(p.DeletedAt!=null)==trash)
          .OrderByDescending(p=>p.LastPlayedAt ?? p.CreatedAt).ToArray().Select(PresentationView).ToArray(),false);

    private static void ValidatePresentation(string path,string format)
    {
        using var file=File.OpenRead(path);
        if(format=="ppt")
        {
            Check(IsLegacyPresentation(file),Failure.UnsupportedFormat);
            return;
        }
        try
        {
            using var zip=new ZipArchive(file,ZipArchiveMode.Read);
            Check(zip.Entries.Count<=30000 && zip.GetEntry("ppt/presentation.xml")!=null &&
                zip.GetEntry("[Content_Types].xml")!=null,Failure.UnsupportedFormat);
            Check(zip.Entries.Sum(e=>e.Length)<=2L*1024*1024*1024,Failure.TooLarge);
            Check(!zip.Entries.Any(e=>e.FullName.Contains("vbaProject",StringComparison.OrdinalIgnoreCase)),
                Failure.UnsupportedFormat);
            var types=zip.GetEntry("[Content_Types].xml")!;
            using var xml=XmlReader.Create(types.Open(),new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,MaxCharactersInDocument=2_000_000});
            bool presentation=false;
            while(xml.Read())
                if(xml.NodeType==XmlNodeType.Element && xml.LocalName=="Override" && xml.GetAttribute("PartName")=="/ppt/presentation.xml")
                    presentation=xml.GetAttribute("ContentType")=="application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml";
            Check(presentation,Failure.UnsupportedFormat);
            // The initial player is local-only. External media and document links
            // may otherwise trigger another application's handlers during playback.
            foreach(var relationship in zip.Entries.Where(e=>e.FullName.EndsWith(".rels",StringComparison.OrdinalIgnoreCase)))
            {
                using var rel=XmlReader.Create(relationship.Open(),new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,MaxCharactersInDocument=2_000_000});
                while(rel.Read())
                    if(rel.NodeType==XmlNodeType.Element && rel.LocalName=="Relationship")
                        Check(!string.Equals(rel.GetAttribute("TargetMode"),"External",StringComparison.OrdinalIgnoreCase),Failure.PolicyDenied);
            }
        }
        catch(Exception ex) when(ex is InvalidDataException or XmlException or OverflowException)
        {throw new WorkbenchException(Failure.UnsupportedFormat);}
    }

    // CFB directory inspection distinguishes normal legacy presentations from
    // arbitrary OLE/Word/Excel documents merely renamed to .ppt. LO still performs
    // the authoritative format/content validation on open.
    private static bool IsLegacyPresentation(FileStream file)
    {
        if(file.Length<512)return false;
        byte[] head=new byte[512];
        file.ReadExactly(head);
        if(!head.AsSpan(0,8).SequenceEqual(new byte[]{0xD0,0xCF,0x11,0xE0,0xA1,0xB1,0x1A,0xE1}) ||
            BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(28))!=0xFFFE)return false;
        int shift=BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(30));
        int major=BinaryPrimitives.ReadUInt16LittleEndian(head.AsSpan(26));
        if((major,shift) is not ((3,9) or (4,12)))return false;
        int size=1<<shift;
        if(file.Length%size!=0)return false;
        long sectors=file.Length/size-1;
        uint U(byte[] data,int offset)=>BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset,4));
        uint fatCount=U(head,44);
        if(fatCount==0 || fatCount>sectors || fatCount>16384)return false;
        const uint End=0xFFFFFFFE,Free=0xFFFFFFFF;
        var fats=new List<uint>();
        var seen=new HashSet<uint>();
        bool AddFat(uint id)
        {
            if(id==Free)return true;
            if(id>=sectors || !seen.Add(id) || fats.Count>=fatCount)return false;
            fats.Add(id);return true;
        }
        byte[] sector=new byte[size];
        bool Read(uint id)
        {
            if(id>=sectors)return false;
            file.Position=((long)id+1)*size;file.ReadExactly(sector);return true;
        }
        for(int offset=76;offset<512;offset+=4)if(!AddFat(U(head,offset)))return false;
        uint dif=U(head,68),difCount=U(head,72);
        if(difCount>sectors || difCount>16384)return false;
        var visited=new HashSet<uint>();
        for(uint n=0;n<difCount;n++)
        {
            if(!visited.Add(dif) || !Read(dif))return false;
            for(int offset=0;offset<size-4;offset+=4)if(!AddFat(U(sector,offset)))return false;
            dif=U(sector,size-4);
        }
        if(fats.Count!=fatCount)return false;
        uint dir=U(head,48);
        visited.Clear();
        while(dir!=End)
        {
            if(visited.Count>=16384 || !visited.Add(dir) || !Read(dir))return false;
            for(int offset=0;offset<size;offset+=128)
            {
                int length=BinaryPrimitives.ReadUInt16LittleEndian(sector.AsSpan(offset+64,2));
                if(sector[offset+66]==2 && length is >=2 and <=64 && length%2==0 &&
                    Encoding.Unicode.GetString(sector,offset,length-2)=="PowerPoint Document")return true;
            }
            long fat=(long)dir/(size/4);
            if(fat>=fats.Count || !Read(fats[(int)fat]))return false;
            dir=U(sector,(int)(dir%(size/4))*4);
        }
        return false;
    }

    public Task<PresentationFileView> ImportPresentationAsync(string path,string? categoryId=null,CancellationToken token=default)
        =>RunAsync(db=>
        {
            PresentationCategoryExists(db,categoryId);
            var format=Path.GetExtension(path).ToLowerInvariant().TrimStart('.');
            Check(format is "ppt" or "pptx",Failure.UnsupportedFormat);
            var info=new FileInfo(path);
            Check(info.Exists,Failure.FileMissing);
            Check(info.Length is >0 and <=PresentationLimit,Failure.TooLarge);
            string name=PresentationName(info.Name,260);
            string title=PresentationName(Path.GetFileNameWithoutExtension(name),240);
            var temp=Inside("staging/"+Keys.New()+".ppt-partial");
            try
            {
                Space(Paths.Library,info.Length);
                string hash;
                long bytes=0;
                using(var input=new FileStream(info.FullName,FileMode.Open,FileAccess.Read,FileShare.Read,256*1024,FileOptions.SequentialScan))
                using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,256*1024,FileOptions.SequentialScan))
                using(var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                {
                    byte[] buffer=new byte[256*1024];
                    int count;
                    while((count=input.Read(buffer))>0)
                    {
                        token.ThrowIfCancellationRequested();
                        bytes+=count;
                        Check(bytes<=PresentationLimit,Failure.TooLarge);
                        sha.AppendData(buffer,0,count);output.Write(buffer,0,count);
                    }
                    output.Flush(true);hash=Convert.ToHexStringLower(sha.GetHashAndReset());
                }
                ValidatePresentation(temp,format);
                var relative=PresentationRelative(hash,format);
                var target=Inside(relative);
                var item=new ObjectInfo(relative,bytes,hash);
                var existing=db.PresentationFile.SingleOrDefault(p=>p.Sha256==hash && p.Format==format);
                if(File.Exists(target))CopyChecked(Paths.Library,relative,null,token,item);
                else
                {
                    Directory.CreateDirectory(Inside(".presentations"));
                    token.ThrowIfCancellationRequested();
                    File.Move(temp,target);
                }
                if(existing!=null)
                {
                    if(existing.DeletedAt!=null){existing.DeletedAt=null;db.LibraryInfo.Single().DataRevision++;}
                    return PresentationView(existing);
                }
                var row=new PresentationRow{Id=Keys.New(),Title=title,OriginalName=name,Format=format,Bytes=bytes,
                    Sha256=hash,CategoryId=categoryId,CreatedAt=Keys.Now};
                db.PresentationFile.Add(row);
                db.LibraryInfo.Single().DataRevision++;
                return PresentationView(row);
            }
            finally{if(File.Exists(temp))File.Delete(temp);}
        },true,token);

    public Task EditPresentationAsync(string id,string title,string? categoryId)=>RunAsync(db=>
    {
        PresentationCategoryExists(db,categoryId);
        var row=RequirePresentation(db,id);
        Check(row.DeletedAt==null,Failure.TargetChanged);
        row.Title=PresentationName(title,240);row.CategoryId=categoryId;
        db.LibraryInfo.Single().DataRevision++;
        return true;
    },true);
    public Task TrashPresentationAsync(string id,bool trash)=>RunAsync(db=>
    {
        var row=RequirePresentation(db,id);
        row.DeletedAt=trash?Keys.Now:null;
        db.LibraryInfo.Single().DataRevision++;
        return true;
    },true);
    // A deterministic same-volume staging name makes a purge recoverable if
    // the process exits between moving the managed file and committing SQLite.
    // The original imported path is never used for removal.
    public Task<int> PurgePresentationAsync(string id,long deletedAt)=>WithMaintenanceAsync(()=>
    {
        using var db=new Catalog(connection);
        using var transaction=db.Database.BeginTransaction();
        var row=RequirePresentation(db,id);
        Check(row.DeletedAt==deletedAt,Failure.TargetChanged);
        Check(row.Format is "ppt" or "pptx",Failure.UnsafePath);
        var item=new ObjectInfo(PresentationRelative(row.Sha256,row.Format),row.Bytes,row.Sha256);
        CheckObject(item);
        string file=Inside(item.Path), staged=Inside(item.Path+".purge");
        Check(!File.Exists(staged),Failure.LibraryBusy);
        bool moved=false;
        try
        {
            if(File.Exists(file))
            {
                CopyChecked(Paths.Library,item.Path,null,default,item);
                File.Move(file,staged);
                moved=true;
            }
            db.PresentationFile.Remove(row);
            db.LibraryInfo.Single().DataRevision++;
            db.SaveChanges();
            transaction.Commit();
        }
        catch
        {
            if(moved && !File.Exists(file))File.Move(staged,file);
            throw;
        }
        return moved && !TryDeletePresentationStage(staged)?1:0;
    },default);

    private static bool TryDeletePresentationStage(string path)
    {
        try{File.Delete(path);return true;}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return false;}
    }

    // Only canonical, verified pending copies may be restored or deleted.
    // Unknown or corrupt files are retained and counted, never blindly removed.
    private int RecoverPresentationPurges(Catalog db)
    {
        string dir=Inside(".presentations");
        if(!Directory.Exists(dir))return 0;
        int pending=0;
        foreach(string found in Directory.EnumerateFiles(dir,"*.purge",SearchOption.TopDirectoryOnly))
        {
            try
            {
                string name=Path.GetFileName(found);
                var parts=name.Split('.');
                if(parts.Length!=3 || !ValidHash(parts[0]) || parts[1] is not ("ppt" or "pptx") || parts[2]!="purge"){pending++;continue;}
                string relative=PresentationRelative(parts[0],parts[1]);
                string file=Inside(relative), staged=Inside(relative+".purge");
                var row=db.PresentationFile.SingleOrDefault(p=>p.Sha256==parts[0] && p.Format==parts[1]);
                long bytes=new FileInfo(staged).Length;
                var item=new ObjectInfo(relative+".purge",row?.Bytes??bytes,parts[0]);
                Check(bytes is >0 and <=PresentationLimit && bytes==item.Bytes,Failure.IntegrityFailed);
                CopyChecked(Paths.Library,item.Path,null,default,item);
                if(row!=null && !File.Exists(file))File.Move(staged,file);
                else
                {
                    if(row!=null)CopyChecked(Paths.Library,relative,null,default,new ObjectInfo(relative,row.Bytes,row.Sha256));
                    if(!TryDeletePresentationStage(staged))pending++;
                }
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or WorkbenchException){pending++;}
        }
        return pending;
    }

    // Verified snapshot for the private engine directory. One streaming read
    // both checks the managed content and writes the disposable playback copy.
    public Task CopyPresentationAsync(string id,string destination,CancellationToken token=default)=>RunAsync(db=>
    {
        var row=RequirePresentation(db,id);
        Check(row.DeletedAt==null,Failure.TargetChanged);
        var item=new ObjectInfo(PresentationRelative(row.Sha256,row.Format),row.Bytes,row.Sha256);
        CheckObject(item);
        string full=Path.GetFullPath(destination);
        string folder=Outside(Path.GetDirectoryName(full)!);
        string target=Path.Combine(folder,Path.GetFileName(full));
        Check(Path.GetExtension(target).Equals("."+row.Format,StringComparison.OrdinalIgnoreCase),Failure.UnsafePath);
        Check(!Path.Exists(target),Failure.UnsafePath);
        Space(folder,item.Bytes);
        // CreateNew means an existing user file can never be overwritten.
        bool created=false;
        try
        {
            using(var input=new FileStream(CheckedFile(Paths.Library,item.Path),FileMode.Open,FileAccess.Read,FileShare.Read,256*1024,FileOptions.SequentialScan))
            {
                Check(input.Length==item.Bytes,Failure.IntegrityFailed);
                using var output=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None,256*1024,FileOptions.SequentialScan);
                created=true;
                using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                byte[] buffer=new byte[256*1024];int n;long total=0;
                while((n=input.Read(buffer))!=0)
                {
                    token.ThrowIfCancellationRequested();
                    total+=n;Check(total<=item.Bytes,Failure.IntegrityFailed);
                    sha.AppendData(buffer,0,n);output.Write(buffer,0,n);
                }
                Check(total==item.Bytes && Convert.ToHexStringLower(sha.GetHashAndReset())==item.Sha256,Failure.IntegrityFailed);
                output.Flush();
                token.ThrowIfCancellationRequested();
            }
            return true;
        }
        catch
        {
            if(created && File.Exists(target))File.Delete(target);
            throw;
        }
    },false,token);

    public Task<string> PresentationPathAsync(string id,CancellationToken token=default)=>RunAsync(db=>
    {
        var row=RequirePresentation(db,id);
        Check(row.DeletedAt==null,Failure.TargetChanged);
        var item=new ObjectInfo(PresentationRelative(row.Sha256,row.Format),row.Bytes,row.Sha256);
        CheckObject(item);
        CopyChecked(Paths.Library,item.Path,null,token,item);
        return Inside(item.Path);
    },false,token);
    public Task RememberPresentationAsync(string id,int slides)=>RunAsync(db=>
    {
        var row=RequirePresentation(db,id);
        Check(slides>0 && slides<=100000,Failure.InvalidInput);
        row.LastPlayedAt=Keys.Now;row.Slides=slides;
        db.LibraryInfo.Single().DataRevision++;
        return true;
    },true);
}
