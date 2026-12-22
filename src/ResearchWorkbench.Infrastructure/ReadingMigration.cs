using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ResearchWorkbench.Infrastructure;

[DbContext(typeof(Catalog)), Migration("20261221000400_Reading")]
public sealed class ReadingMigration : Migration
{
    protected override void Up(MigrationBuilder b)=>b.Sql("""
        ALTER TABLE ReadingPosition ADD COLUMN Rotation INTEGER NOT NULL DEFAULT 0 CHECK(Rotation IN (0,90,180,270));
        CREATE TABLE Annotation(
          Id TEXT PRIMARY KEY,AttachmentId TEXT NOT NULL REFERENCES Attachment ON DELETE CASCADE,
          PageNo INTEGER NOT NULL CHECK(PageNo>0),Scale REAL NOT NULL CHECK(Scale BETWEEN 0.25 AND 4),
          Rotation INTEGER NOT NULL CHECK(Rotation IN (0,90,180,270)),Geometry TEXT NOT NULL,
          Kind TEXT NOT NULL CHECK(Kind IN ('Text','Area')),Quote TEXT NOT NULL,Comment TEXT NOT NULL,
          Color TEXT NOT NULL CHECK(Color IN ('Gold','Mint','Blue','Rose')),Revision INTEGER NOT NULL,
          CreatedAt INTEGER NOT NULL,UpdatedAt INTEGER NOT NULL);
        CREATE INDEX annotation_page ON Annotation(AttachmentId,PageNo);
        CREATE TABLE NoteAnnotation(NoteId TEXT NOT NULL REFERENCES Note ON DELETE CASCADE,
          AnnotationId TEXT NOT NULL REFERENCES Annotation ON DELETE CASCADE, Position INTEGER NOT NULL,
          PRIMARY KEY(NoteId,AnnotationId));
        CREATE TABLE Draft(Id TEXT PRIMARY KEY,Kind TEXT NOT NULL CHECK(Kind IN ('Note','Citation')),
          PaperId TEXT REFERENCES Paper ON DELETE CASCADE,BaseRevision INTEGER,Body TEXT NOT NULL,SavedAt INTEGER NOT NULL);
        CREATE INDEX draft_owner ON Draft(PaperId);
        CREATE VIEW IndexedDocument AS
          SELECT s.RowKey,s.PaperId,s.Title,s.Authors,s.Identifiers,
            s.Notes||coalesce((SELECT char(10)||group_concat(m.Quote||char(10)||m.Comment,char(10))
              FROM Attachment a JOIN Annotation m ON m.AttachmentId=a.Id WHERE a.PaperId=s.PaperId),'') Notes
          FROM SearchDocument s;
        DROP TRIGGER search_add;
        CREATE TRIGGER search_add AFTER INSERT ON SearchDocument BEGIN
          INSERT INTO SearchFts(rowid,PaperId,Title,Authors,Identifiers,Notes) SELECT * FROM IndexedDocument WHERE RowKey=NEW.RowKey;
        END;
        UPDATE LibraryInfo SET SchemaVersion=4;
        """);
    protected override void Down(MigrationBuilder b)=>throw new NotSupportedException();
}
