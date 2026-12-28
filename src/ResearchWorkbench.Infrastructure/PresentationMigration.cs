using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ResearchWorkbench.Infrastructure;

[DbContext(typeof(Catalog)), Migration("20261227000600_Presentations")]
public sealed class PresentationMigration : Migration
{
    protected override void Up(MigrationBuilder b)=>b.Sql("""
        CREATE TABLE PresentationCategory(Id TEXT PRIMARY KEY, Name TEXT NOT NULL UNIQUE CHECK(length(Name) BETWEEN 1 AND 120));
        CREATE TABLE PresentationFile(
          Id TEXT PRIMARY KEY, Title TEXT NOT NULL CHECK(length(Title) BETWEEN 1 AND 240),
          OriginalName TEXT NOT NULL CHECK(length(OriginalName) BETWEEN 1 AND 260),
          Format TEXT NOT NULL CHECK(Format IN ('ppt','pptx')),
          Bytes INTEGER NOT NULL CHECK(Bytes BETWEEN 1 AND 536870912),
          Sha256 TEXT NOT NULL CHECK(length(Sha256)=64),
          CategoryId TEXT REFERENCES PresentationCategory(Id) ON DELETE SET NULL,
          CreatedAt INTEGER NOT NULL, LastPlayedAt INTEGER, Slides INTEGER NOT NULL DEFAULT 0 CHECK(Slides>=0),
          DeletedAt INTEGER, UNIQUE(Sha256,Format));
        UPDATE LibraryInfo SET SchemaVersion=6;
        """);
    protected override void Down(MigrationBuilder b)=>throw new NotSupportedException();
}

internal sealed partial class Catalog
{
    public DbSet<PresentationCategoryRow> PresentationCategory=>Set<PresentationCategoryRow>();
    public DbSet<PresentationRow> PresentationFile=>Set<PresentationRow>();
}

internal sealed class PresentationCategoryRow
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
}
internal sealed class PresentationRow
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string OriginalName { get; set; } = "";
    public string Format { get; set; } = "";
    public long Bytes { get; set; }
    public string Sha256 { get; set; } = "";
    public string? CategoryId { get; set; }
    public long CreatedAt { get; set; }
    public long? LastPlayedAt { get; set; }
    public int Slides { get; set; }
    public long? DeletedAt { get; set; }
}
