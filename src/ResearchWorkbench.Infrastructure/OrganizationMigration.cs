using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ResearchWorkbench.Infrastructure;

// Keep foreign keys enabled throughout. Rebuild only the two tables whose v2
// uniqueness constraints would destroy distinct attachment IDs or block sibling names.
[DbContext(typeof(Catalog)), Migration("20261220000300_Organization")]
public sealed class OrganizationMigration : Migration
{
    protected override void Up(MigrationBuilder b) => b.Sql("""
        ALTER TABLE Paper ADD COLUMN Volume TEXT NOT NULL DEFAULT '';
        ALTER TABLE Paper ADD COLUMN Issue TEXT NOT NULL DEFAULT '';
        ALTER TABLE Paper ADD COLUMN Pages TEXT NOT NULL DEFAULT '';
        ALTER TABLE Paper ADD COLUMN Abstract TEXT NOT NULL DEFAULT '';
        CREATE TEMP TABLE prior_members AS SELECT * FROM PaperProject;
        CREATE TEMP TABLE prior_projects AS SELECT * FROM Project;
        DELETE FROM PaperProject;
        DROP TABLE Project;
        CREATE TABLE Project(Id TEXT PRIMARY KEY,CreatedAt INTEGER NOT NULL,UpdatedAt INTEGER NOT NULL,
          Revision INTEGER NOT NULL,Name TEXT NOT NULL CHECK(trim(Name)<>''),ParentId TEXT REFERENCES Project CHECK(ParentId<>Id));
        CREATE UNIQUE INDEX project_siblings ON Project(ifnull(ParentId,''),Name);
        INSERT INTO Project SELECT *,NULL FROM prior_projects;
        INSERT INTO PaperProject SELECT * FROM prior_members;
        DROP TABLE prior_projects;
        DROP TABLE prior_members;

        CREATE TEMP TABLE prior_positions AS SELECT * FROM ReadingPosition;
        CREATE TEMP TABLE prior_defaults AS SELECT Id,DefaultAttachmentId FROM Paper WHERE DefaultAttachmentId IS NOT NULL;
        CREATE TEMP TABLE prior_results AS SELECT Id,ResultAttachmentId FROM TransferJob WHERE ResultAttachmentId IS NOT NULL;
        CREATE TEMP TABLE prior_files AS SELECT * FROM Attachment;
        DELETE FROM ReadingPosition;
        UPDATE TransferJob SET ResultAttachmentId=NULL WHERE ResultAttachmentId IS NOT NULL;
        UPDATE Paper SET DefaultAttachmentId=NULL WHERE DefaultAttachmentId IS NOT NULL;
        DROP TABLE Attachment;
        CREATE TABLE Attachment(Id TEXT PRIMARY KEY,CreatedAt INTEGER NOT NULL,UpdatedAt INTEGER NOT NULL,Revision INTEGER NOT NULL,
          PaperId TEXT NOT NULL REFERENCES Paper, FileObjectId TEXT NOT NULL REFERENCES FileObject,SourceId TEXT NOT NULL REFERENCES Source,
          Role TEXT NOT NULL,VersionLabel TEXT NOT NULL,PageCount INTEGER NOT NULL CHECK(PageCount>0),ValidatedAt INTEGER NOT NULL);
        CREATE INDEX attachment_owner ON Attachment(PaperId,FileObjectId,Role);
        CREATE INDEX attachment_object ON Attachment(FileObjectId);
        INSERT INTO Attachment SELECT * FROM prior_files;
        INSERT INTO ReadingPosition SELECT * FROM prior_positions;
        UPDATE Paper SET DefaultAttachmentId=d.DefaultAttachmentId FROM prior_defaults d WHERE d.Id=Paper.Id;
        UPDATE TransferJob SET ResultAttachmentId=j.ResultAttachmentId FROM prior_results j WHERE j.Id=TransferJob.Id;
        DROP TABLE prior_files;
        DROP TABLE prior_positions;
        DROP TABLE prior_defaults;
        DROP TABLE prior_results;
        CREATE TABLE PaperRelation(FirstId TEXT REFERENCES Paper,SecondId TEXT REFERENCES Paper,
          CHECK(FirstId<SecondId), PRIMARY KEY(FirstId,SecondId));
        CREATE TABLE MergeHistory(RetiredId TEXT PRIMARY KEY,SurvivorId TEXT NOT NULL,OperationId TEXT UNIQUE,MergedAt INTEGER);
        CREATE TABLE Cleanup(FileObjectId TEXT PRIMARY KEY REFERENCES FileObject);
        UPDATE LibraryInfo SET SchemaVersion=3;
        """);
    protected override void Down(MigrationBuilder b) => throw new NotSupportedException();
}
