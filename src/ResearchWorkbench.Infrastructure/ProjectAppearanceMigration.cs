using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ResearchWorkbench.Infrastructure;

[DbContext(typeof(Catalog)), Migration("20261226000500_ProjectAppearance")]
public sealed class ProjectAppearanceMigration : Migration
{
    protected override void Up(MigrationBuilder b)=>b.Sql("""
        ALTER TABLE Project ADD COLUMN Description TEXT NOT NULL DEFAULT '' CHECK(length(Description)<=2000);
        ALTER TABLE Project ADD COLUMN Color TEXT NOT NULL DEFAULT '#527CA8'
          CHECK(length(Color)=7 AND substr(Color,1,1)='#' AND length(trim(substr(Color,2),'0123456789ABCDEFabcdef'))=0);
        UPDATE LibraryInfo SET SchemaVersion=5;
        """);
    protected override void Down(MigrationBuilder b)=>throw new NotSupportedException();
}
