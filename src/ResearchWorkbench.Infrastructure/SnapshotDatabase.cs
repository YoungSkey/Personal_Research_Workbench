using Microsoft.Data.Sqlite;
using ResearchWorkbench.Application;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ResearchWorkbench.Domain;

namespace ResearchWorkbench.Infrastructure;

public sealed partial class Library
{
    // Only permanent records are projected into a new database. In particular, none
    // of the transfer, cleanup, FTS or operation history pages can leak into it.
    private static readonly string[] OriginalTables=[
        "LibraryInfo","Paper","Project","PaperProject","PaperAuthor","Identifier","Source",
        "FieldOrigin","Note","FileObject","Attachment","ReadingPosition","PaperRelation","MergeHistory"
    ];
    private static readonly string[] DataTables=[..OriginalTables,"Annotation","NoteAnnotation","Draft"];
    private static readonly string[] PresentationTables=[..DataTables,"PresentationCategory","PresentationFile"];
    private static string[] Tables(int schema)=>schema==3?OriginalTables:schema<6?DataTables:PresentationTables;
    private sealed record ObjectInfo(string Path,long Bytes,string Sha256);
    private sealed record Inventory(string Id,long Revision,int Trashed,Dictionary<string,long> Counts,ObjectInfo[] Files);
    private static void Check(bool valid,Failure code=Failure.IntegrityFailed)
    {
        if(!valid)throw new WorkbenchException(code);
    }

    private static SqliteConnection Connect(string file,bool readOnly=false)
    {
        var db=new SqliteConnection(new SqliteConnectionStringBuilder{
            DataSource=file,Pooling=false,ForeignKeys=true,Mode=readOnly?SqliteOpenMode.ReadOnly:SqliteOpenMode.ReadWriteCreate
        }.ToString());
        db.Open();
        return db;
    }
    private static SqliteCommand Sql(SqliteConnection db,string sql,SqliteTransaction? transaction=null)
    {
        var cmd=db.CreateCommand();
        cmd.Transaction=transaction;
        cmd.CommandText=sql;
        return cmd;
    }
    private static void Execute(SqliteConnection db,string sql,SqliteTransaction? transaction=null)
    {
        using var cmd=Sql(db,sql,transaction);
        cmd.ExecuteNonQuery();
    }
    private static long Number(SqliteConnection db,string sql)
    {
        using var cmd=Sql(db,sql);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }
    private static void CheckDatabase(SqliteConnection db,int schema=Version)
    {
        using var integrity=Sql(db,"PRAGMA integrity_check");
        Check((string?)integrity.ExecuteScalar()=="ok");
        using var fk=Sql(db,"PRAGMA foreign_key_check");
        Check(fk.ExecuteScalar()==null);
        long version=Number(db,"SELECT SchemaVersion FROM LibraryInfo WHERE Id=1");
        Check(version<=Version,Failure.SchemaTooNew);
        Check(version==schema && Number(db,"SELECT count(*) FROM LibraryInfo")==1);
        if(schema>=5)
            Check(Number(db,"SELECT EXISTS(SELECT 1 FROM Project WHERE length(Description)>2000 OR length(Color)<>7 OR substr(Color,1,1)<>'#' OR length(trim(substr(Color,2),'0123456789ABCDEFabcdef'))<>0)")==0);
        if(schema>=4)
        {
            Check(Number(db,"""
                SELECT EXISTS(SELECT 1 FROM Annotation m JOIN Attachment a ON a.Id=m.AttachmentId
                   WHERE m.PageNo NOT BETWEEN 1 AND a.PageCount OR m.Rotation NOT IN (0,90,180,270)
                     OR m.Scale NOT BETWEEN 0.25 AND 4 OR length(m.Quote)>2048 OR length(m.Comment)>4000)
                OR EXISTS(SELECT 1 FROM NoteAnnotation n JOIN Note t ON t.Id=n.NoteId JOIN Annotation m ON m.Id=n.AnnotationId
                   JOIN Attachment a ON a.Id=m.AttachmentId WHERE a.PaperId<>t.PaperId)
                """)==0);
            using var areas=Sql(db,"SELECT Geometry,Kind,Comment FROM Annotation");
            using var records=areas.ExecuteReader();
            while(records.Read())
            {
                string shape=records.GetString(0);
                Check(shape.Length<=32768 && JsonSerializer.Deserialize<PageGeometry>(shape) is {Valid:true} geometry &&
                    ((geometry.Ink==null && !geometry.Bookmark) || records.GetString(1)=="Area") &&
                    (!geometry.Bookmark || !string.IsNullOrWhiteSpace(records.GetString(2))));
            }
        }
        Check(Number(db,"""
            SELECT EXISTS(SELECT 1 FROM ReadingPosition r JOIN Attachment a ON a.Id=r.AttachmentId
                 WHERE r.PageNo IS NULL OR r.PageNo NOT BETWEEN 1 AND a.PageCount OR r.Scale IS NULL
                 OR r.Scale NOT BETWEEN 0.25 AND 4 OR r.OffsetX IS NULL OR r.OffsetY IS NULL)
              OR EXISTS(SELECT 1 FROM Paper p JOIN Attachment a ON a.Id=p.DefaultAttachmentId
                 WHERE a.PaperId<>p.Id OR a.Role<>'Main')
              OR EXISTS(SELECT 1 FROM Attachment a JOIN Source s ON s.Id=a.SourceId WHERE a.PaperId<>s.PaperId)
              OR EXISTS(SELECT 1 FROM FieldOrigin f JOIN Source s ON s.Id=f.SourceId WHERE f.PaperId<>s.PaperId)
              OR EXISTS(SELECT 1 FROM Paper p WHERE NOT EXISTS
                 (SELECT 1 FROM Source s WHERE s.PaperId=p.Id AND s.Role='Discovery'))
              OR EXISTS(SELECT 1 FROM MergeHistory m WHERE NOT EXISTS(SELECT 1 FROM Paper p WHERE p.Id=m.SurvivorId))
              OR EXISTS(SELECT 1 FROM Project WHERE Id NOT IN (
                 WITH RECURSIVE tree(Id) AS (SELECT Id FROM Project WHERE ParentId IS NULL
                 UNION SELECT p.Id FROM Project p JOIN tree t ON p.ParentId=t.Id) SELECT Id FROM tree))
            """)==0);
    }
    private static Inventory InspectDatabase(SqliteConnection db,bool archive,int schema=Version)
    {
        CheckDatabase(db,schema);
        if(archive)
        {
            foreach(var name in new[]{"TransferJob","WriteReceipt","Cleanup","SearchDocument","SearchFts"})
                Check(Number(db,$"SELECT count(*) FROM {name}")==0);
            Check(Number(db,"SELECT count(*) FROM FileObject f WHERE NOT EXISTS(SELECT 1 FROM Attachment a WHERE a.FileObjectId=f.Id)")==0);
        }
        using var id=Sql(db,"SELECT LibraryId FROM LibraryInfo");
        var key=(string)id.ExecuteScalar()!;
        Check(Guid.TryParseExact(key,"D",out _));
        var counts=Tables(schema).ToDictionary(name=>name,name=>Number(db,$"SELECT count(*) FROM {name}"));
        var revision=Number(db,"SELECT DataRevision FROM LibraryInfo");
        var trash=checked((int)Number(db,"SELECT count(*) FROM Paper WHERE DeletedAt IS NOT NULL"));
        using var objects=Sql(db,"""
            SELECT RelativePath,ByteLength,Sha256,IntegrityState FROM FileObject f
            WHERE EXISTS(SELECT 1 FROM Attachment WHERE FileObjectId=f.Id) ORDER BY RelativePath
            """);
        using var rows=objects.ExecuteReader();
        var files=new List<ObjectInfo>();
        while(rows.Read())
        {
            var item=new ObjectInfo(rows.GetString(0),rows.GetInt64(1),rows.GetString(2));
            Check(rows.GetString(3)=="Ok");
            CheckObject(item);
            files.Add(item);
        }
        rows.Close();
        if(schema>=6)
        {
            using var presentations=Sql(db,"SELECT Sha256,Format,Bytes FROM PresentationFile");
            using var ppt=presentations.ExecuteReader();
            while(ppt.Read())
            {
                var hash=ppt.GetString(0);
                var format=ppt.GetString(1);
                Check(format is "ppt" or "pptx");
                var item=new ObjectInfo(PresentationRelative(hash,format),ppt.GetInt64(2),hash);
                CheckObject(item);
                files.Add(item);
            }
        }
        return new(key,revision,trash,counts,files.OrderBy(f=>f.Path,StringComparer.Ordinal).ToArray());
    }

    private static void CheckObject(ObjectInfo entry)
    {
        Check(ValidHash(entry.Sha256),Failure.UnsafePath);
        bool ppt=entry.Path==PresentationRelative(entry.Sha256,"ppt") || entry.Path==PresentationRelative(entry.Sha256,"pptx");
        Check(ppt || entry.Path==ObjectPath(entry.Sha256),Failure.UnsafePath);
        Check(entry.Bytes>0 && entry.Bytes<=(ppt?PresentationLimit:FileLimits.Bytes));
    }

    private static void ProjectDatabase(SqliteConnection source,string output,bool rebuild,CancellationToken token,int schema=Version)
    {
        Check(!File.Exists(output),Failure.UnsafePath);
        using var target=new Catalog(new SqliteConnectionStringBuilder{
            DataSource=output,Pooling=false,ForeignKeys=true
        }.ToString());
        target.Database.OpenConnection();
        target.Database.Migrate();
        var db=(SqliteConnection)target.Database.GetDbConnection();
        using var transaction=db.BeginTransaction();
        Execute(db,"PRAGMA defer_foreign_keys=ON",transaction);
        foreach(string table in Tables(schema))
        {
            token.ThrowIfCancellationRequested();
            string filter=table=="FileObject"?" WHERE EXISTS (SELECT 1 FROM Attachment WHERE FileObjectId=FileObject.Id)":"";
            var projection=schema==3 && table=="ReadingPosition"?"*,0":
                schema<5 && table=="Project"?"*,'','#527CA8'":"*";
            using var select=Sql(source,$"SELECT {projection} FROM {table}"+filter);
            using var rows=select.ExecuteReader();
            using var insert=db.CreateCommand();
            insert.Transaction=transaction;
            var names=Enumerable.Range(0,rows.FieldCount).Select(i=>"$x"+i).ToArray();
            insert.CommandText=$"INSERT INTO {table} VALUES("+string.Join(',',names)+")";
            foreach(string name in names)insert.Parameters.AddWithValue(name,DBNull.Value);
            while(rows.Read())
            {
                token.ThrowIfCancellationRequested();
                for(int i=0;i<names.Length;i++)insert.Parameters[i].Value=rows.GetValue(i);
                insert.ExecuteNonQuery();
            }
        }
        if(schema<Version)Execute(db,$"UPDATE LibraryInfo SET SchemaVersion={Version}",transaction);
        if(rebuild)Execute(db,PopulateSearch,transaction);
        transaction.Commit();
        if(rebuild)Check(Number(db,"SELECT count(*) FROM SearchFts")==Number(db,"SELECT count(*) FROM Paper WHERE DeletedAt IS NULL"));
    }

    private void Snapshot(string destination,CancellationToken token)
    {
        using var source=Connect(Inside("library.db"),true);
        using var copy=Connect(":memory:");
        source.BackupDatabase(copy);
        token.ThrowIfCancellationRequested();
        CheckDatabase(copy);
        ProjectDatabase(copy,destination,false,token);
    }
}
