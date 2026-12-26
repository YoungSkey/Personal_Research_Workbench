using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ResearchWorkbench.Domain;

namespace ResearchWorkbench.Infrastructure;

internal abstract class Row
{
    public string Id { get; set; } = Keys.New();
    public long CreatedAt { get; set; } = Keys.Now;
    public long UpdatedAt { get; set; } = Keys.Now;
    public int Revision { get; set; } = 1;
}
internal sealed class Paper : Row
{
    public string Title { get; set; } = "";
    public string TitleKey { get; set; } = "";
    public string Venue { get; set; } = "";
    public string Volume { get; set; } = "";
    public string Issue { get; set; } = "";
    public string Pages { get; set; } = "";
    public string Abstract { get; set; } = "";
    public int? Year { get; set; }
    public string ReadingState { get; set; } = "Unread";
    public string? DefaultAttachmentId { get; set; }
    public long? DeletedAt { get; set; }
}
internal sealed class Project : Row
{
    public string? ParentId { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Color { get; set; } = "#527CA8";
}
internal sealed class TransferJob : Row
{
    public string OperationId { get; set; } = "";
    public string? RetryOfJobId { get; set; }
    public string SourceKey { get; set; } = "";
    public string? ContextId { get; set; }
    public string? TargetPaperId { get; set; }
    public string? TargetProjectId { get; set; }
    public int? TargetRevision { get; set; }
    public string State { get; set; } = "Queued";
    public string? ExpectedHash { get; set; }
    public long BytesDone { get; set; }
    public string? ErrorCode { get; set; }
    public string? ResultAttachmentId { get; set; }
    public bool Reused { get; set; }
}
internal sealed class Attachment : Row
{
    public string PaperId { get; set; } = "";
    public string FileObjectId { get; set; } = "";
    public string SourceId { get; set; } = "";
    public string Role { get; set; } = "Main";
    public string VersionLabel { get; set; } = "Unknown";
    public int PageCount { get; set; }
    public long ValidatedAt { get; set; } = Keys.Now;
}
internal sealed class FileObject : Row
{
    public string Sha256 { get; set; } = "";
    public string RelativePath { get; set; } = "";
    public long ByteLength { get; set; }
    public string IntegrityState { get; set; } = "Ok";
    public long CheckedAt { get; set; } = Keys.Now;
}
internal sealed class WriteReceipt
{
    [System.ComponentModel.DataAnnotations.Key] public string OperationId { get; set; } = "";
    public string Action { get; set; } = "";
    public string InputDigest { get; set; } = "";
    public string ResultRef { get; set; } = "";
    public long CommittedAt { get; set; } = Keys.Now;
}
internal sealed partial class Catalog
{
    public DbSet<Paper> Paper => Set<Paper>();
    public DbSet<Project> Project => Set<Project>();
    public DbSet<FileObject> FileObject => Set<FileObject>();
    public DbSet<Attachment> Attachment => Set<Attachment>();
    public DbSet<TransferJob> TransferJob => Set<TransferJob>();
    public DbSet<WriteReceipt> WriteReceipt => Set<WriteReceipt>();
    protected override void OnModelCreating(ModelBuilder model)
    {
        foreach (var type in model.Model.GetEntityTypes().Where(t => typeof(Row).IsAssignableFrom(t.ClrType)))
            type.FindProperty("Revision")!.IsConcurrencyToken = true;
    }
    public override int SaveChanges()
    {
        foreach (var e in ChangeTracker.Entries<Row>().Where(e => e.State == EntityState.Modified))
        {
            e.Entity.UpdatedAt = Keys.Now;
            e.Entity.Revision++;
        }
        return base.SaveChanges();
    }
}

[DbContext(typeof(Catalog)), Migration("20261219000200_Workspace")]
public sealed class WorkspaceMigration : Migration
{
    private const string RowColumns = "Id TEXT PRIMARY KEY, CreatedAt INTEGER NOT NULL, UpdatedAt INTEGER NOT NULL, Revision INTEGER NOT NULL";
    protected override void Up(MigrationBuilder b) => b.Sql($"""
        CREATE TABLE Paper({RowColumns}, Title TEXT NOT NULL CHECK(trim(Title)<>''), TitleKey TEXT NOT NULL,
          Year INTEGER, Venue TEXT NOT NULL, ReadingState TEXT NOT NULL, DefaultAttachmentId TEXT REFERENCES Attachment, DeletedAt INTEGER);
        CREATE INDEX paper_key ON Paper(TitleKey,Year);
        CREATE INDEX paper_active ON Paper(DeletedAt,ReadingState);
        CREATE TABLE Project({RowColumns},Name TEXT NOT NULL UNIQUE CHECK(trim(Name)<>''));
        CREATE TABLE PaperProject(PaperId TEXT REFERENCES Paper, ProjectId TEXT REFERENCES Project, AddedAt INTEGER NOT NULL, PRIMARY KEY(PaperId,ProjectId));
        CREATE INDEX by_project ON PaperProject(ProjectId);
        CREATE TABLE PaperAuthor(PaperId TEXT REFERENCES Paper, Position INTEGER, DisplayName TEXT NOT NULL, PRIMARY KEY(PaperId,Position));
        CREATE TABLE Identifier(Id TEXT PRIMARY KEY, PaperId TEXT REFERENCES Paper, Kind TEXT NOT NULL, RawValue TEXT NOT NULL,
          NormalizedValue TEXT NOT NULL, UNIQUE(PaperId,Kind,NormalizedValue));
        CREATE INDEX lookup_id ON Identifier(Kind,NormalizedValue);
        CREATE TABLE Source(Id TEXT PRIMARY KEY, PaperId TEXT REFERENCES Paper, Provider TEXT NOT NULL, Role TEXT NOT NULL, AcquiredAt INTEGER NOT NULL);
        CREATE TABLE FieldOrigin(PaperId TEXT REFERENCES Paper, FieldName TEXT, SourceId TEXT REFERENCES Source,
          Locked INTEGER CHECK(Locked IN(0,1)), ConfirmedAt INTEGER, PRIMARY KEY(PaperId,FieldName));
        CREATE TABLE Note({RowColumns},PaperId TEXT REFERENCES Paper,Body TEXT NOT NULL);
        CREATE TABLE FileObject({RowColumns}, Sha256 TEXT NOT NULL UNIQUE, RelativePath TEXT NOT NULL UNIQUE,
          ByteLength INTEGER NOT NULL CHECK(ByteLength>0), IntegrityState TEXT NOT NULL, CheckedAt INTEGER NOT NULL);
        CREATE TABLE Attachment({RowColumns}, PaperId TEXT NOT NULL REFERENCES Paper, FileObjectId TEXT NOT NULL REFERENCES FileObject,
          SourceId TEXT NOT NULL REFERENCES Source, Role TEXT NOT NULL, VersionLabel TEXT NOT NULL, PageCount INTEGER NOT NULL CHECK(PageCount>0),
          ValidatedAt INTEGER NOT NULL, UNIQUE(PaperId,FileObjectId,Role));
        CREATE TRIGGER check_default BEFORE UPDATE OF DefaultAttachmentId ON Paper
        WHEN NEW.DefaultAttachmentId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM Attachment
          WHERE Id=NEW.DefaultAttachmentId AND PaperId=NEW.Id AND Role='Main')
        BEGIN SELECT RAISE(ABORT, 'Invalid default'); END;
        CREATE TABLE ReadingPosition(AttachmentId TEXT PRIMARY KEY REFERENCES Attachment, PageNo INTEGER CHECK(PageNo>0),
          Scale REAL CHECK(Scale>0), OffsetX REAL CHECK(OffsetX BETWEEN 0 AND 1), OffsetY REAL CHECK(OffsetY BETWEEN 0 AND 1), LastReadAt INTEGER);
        CREATE INDEX recent ON ReadingPosition(LastReadAt);
        CREATE TABLE TransferJob({RowColumns}, OperationId TEXT NOT NULL UNIQUE, RetryOfJobId TEXT REFERENCES TransferJob, SourceKey TEXT NOT NULL,
          ContextId TEXT, TargetPaperId TEXT, TargetProjectId TEXT, TargetRevision INTEGER, State TEXT NOT NULL, ExpectedHash TEXT,
          BytesDone INTEGER NOT NULL, ErrorCode TEXT, ResultAttachmentId TEXT REFERENCES Attachment, Reused INTEGER CHECK(Reused IN(0,1)));
        CREATE INDEX job_state ON TransferJob(State,UpdatedAt);
        CREATE TABLE WriteReceipt(OperationId TEXT PRIMARY KEY, Action TEXT NOT NULL, InputDigest TEXT NOT NULL, ResultRef TEXT NOT NULL, CommittedAt INTEGER NOT NULL);
        CREATE TABLE SearchDocument(RowKey INTEGER PRIMARY KEY,PaperId TEXT UNIQUE REFERENCES Paper, Title TEXT,Authors TEXT,Identifiers TEXT,Notes TEXT);
        CREATE TRIGGER search_add AFTER INSERT ON SearchDocument BEGIN
          INSERT INTO SearchFts(rowid,PaperId,Title,Authors,Identifiers,Notes) VALUES(NEW.RowKey,NEW.PaperId,NEW.Title,NEW.Authors,NEW.Identifiers,NEW.Notes); END;
        CREATE TRIGGER search_remove AFTER DELETE ON SearchDocument BEGIN DELETE FROM SearchFts WHERE rowid=OLD.RowKey; END;
        CREATE TRIGGER search_trash AFTER UPDATE OF DeletedAt ON Paper WHEN NEW.DeletedAt IS NOT NULL BEGIN
          DELETE FROM SearchDocument WHERE PaperId=NEW.Id; END;
        UPDATE LibraryInfo SET SchemaVersion=2;
        """);
    protected override void Down(MigrationBuilder b) => throw new NotSupportedException();
}
