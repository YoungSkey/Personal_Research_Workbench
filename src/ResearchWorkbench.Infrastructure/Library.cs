using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ResearchWorkbench.Application;
using ResearchWorkbench.Domain;

namespace ResearchWorkbench.Infrastructure;

internal sealed partial class Catalog(string connection) : DbContext
{
    protected override void OnConfiguring(DbContextOptionsBuilder options) => options.UseSqlite(connection);
    public DbSet<LibraryInfo> LibraryInfo => Set<LibraryInfo>();
}

internal sealed class LibraryInfo
{
    public int Id { get; set; } = 1;
    public string LibraryId { get; set; } = Keys.New();
    public int SchemaVersion { get; set; } = 1;
    public long DataRevision { get; set; }
    public string PolicyRevision { get; set; } = "1";
    public long CreatedAt { get; set; } = Keys.Now;
}

[DbContext(typeof(Catalog)), Migration("20261219000100_EmptyLibrary")]
public sealed class EmptyLibrary : Migration
{
    protected override void Up(MigrationBuilder b) => b.Sql("""
        CREATE TABLE LibraryInfo(Id INTEGER PRIMARY KEY CHECK(Id=1), LibraryId TEXT NOT NULL,
          SchemaVersion INTEGER NOT NULL, DataRevision INTEGER NOT NULL, PolicyRevision TEXT NOT NULL, CreatedAt INTEGER NOT NULL);
        CREATE VIRTUAL TABLE SearchFts USING fts5(PaperId UNINDEXED, Title, Authors, Identifiers, Notes, tokenize='trigram');
        """);
    protected override void Down(MigrationBuilder b) => throw new NotSupportedException();
}

public sealed partial class Library : IWorkspace
{
    private readonly FileStream lease;
    private readonly string connection;
    private readonly SemaphoreSlim writer = new(1), readers = new(4);
    public Locations Paths { get; }
    public string LibraryId { get; private set; } = "";
    internal const int Version = 6;

    public static Task<Library> OpenAsync(Locations paths, bool allowUpgrade=true) => Task.Run(() =>
    {
        var instance = new Library(paths);
        try
        {
            instance.Initialize(allowUpgrade);
            return instance;
        }
        catch { instance.Dispose(); throw; }
    });

    private Library(Locations paths)
    {
        Paths = paths;
        Directory.CreateDirectory(paths.Library);
        if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(paths.Library))!).AvailableFreeSpace < 16 * 1024 * 1024)
            throw new WorkbenchException(Failure.StorageFull);
        try { lease = new FileStream(Inside(".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new WorkbenchException(Failure.LibraryBusy); }
        connection = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(paths.Library, "library.db"), ForeignKeys = true, Pooling = false
        }.ToString();
    }

    internal string Inside(string relative)
    {
        if (Path.IsPathRooted(relative) || relative.Contains(':')) throw new WorkbenchException(Failure.UnsafePath);
        string path = Path.GetFullPath(Paths.Library);
        foreach (string part in new[] { "" }.Concat(relative.Split('/', '\\')))
        {
            if (part is "." or "..") throw new WorkbenchException(Failure.UnsafePath);
            path = Path.Combine(path, part);
            var info = new FileInfo(path);
            if (info.LinkTarget != null || (Path.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)))
                throw new WorkbenchException(Failure.UnsafePath);
        }
        return path;
    }

    private void Initialize(bool allowUpgrade)
    {
        string dbPath = Inside("library.db");
        foreach (var suffix in new[] { "-shm", "-wal", "-journal" }) Inside("library.db" + suffix);
        if (File.Exists(dbPath) && new FileInfo(dbPath).Length > 0)
        {
            using var check = new SqliteConnection(new SqliteConnectionStringBuilder(connection)
                { Mode = SqliteOpenMode.ReadOnly }.ToString());
            check.Open();
            using var cmd = check.CreateCommand();
            cmd.CommandText = "SELECT SchemaVersion FROM LibraryInfo WHERE Id=1";
            var version = Convert.ToInt32(cmd.ExecuteScalar());
            if (version > Version) throw new WorkbenchException(Failure.SchemaTooNew);
            if (version < Version)
            {
                if (!allowUpgrade) throw new WorkbenchException(Failure.UpgradeRequired);
                using var copy = new SqliteConnection(new SqliteConnectionStringBuilder(connection)
                    { DataSource = Inside($"pre-v{Version}-{Keys.New()}.db") }.ToString());
                copy.Open();
                check.BackupDatabase(copy);
            }
        }
        using var db = new Catalog(connection);
        db.Database.OpenConnection();
        // The exclusive library lease rules out a live migrator. A crash can leave
        // EF's SQLite lock row behind even when SQLite rolled the transaction back.
        if (db.Database.SqlQueryRaw<int>("SELECT 1 AS Value FROM sqlite_master WHERE type='table' AND name='__EFMigrationsLock'").Any())
            db.Database.ExecuteSqlRaw("DELETE FROM __EFMigrationsLock");
        db.Database.Migrate();
        if (!db.LibraryInfo.Any())
        {
            db.LibraryInfo.Add(new() { SchemaVersion = Version });
            db.SaveChanges();
        }
        LibraryId = db.LibraryInfo.Single().LibraryId;
        if (db.LibraryInfo.Single().SchemaVersion != Version ||
            db.Database.SqlQueryRaw<long>("PRAGMA foreign_keys").AsEnumerable().Single() != 1 ||
            db.Database.SqlQueryRaw<string>("PRAGMA quick_check").AsEnumerable().Single() != "ok")
            throw new WorkbenchException(Failure.IntegrityFailed);
        using (var check = db.Database.GetDbConnection().CreateCommand())
        {
            check.CommandText="PRAGMA foreign_key_check";
            using var invalid=check.ExecuteReader();
            if (invalid.Read()) throw new WorkbenchException(Failure.IntegrityFailed);
        }
        if (!db.Database.SqlQueryRaw<int>("SELECT 1 AS Value FROM sqlite_master WHERE type='table' AND name='SearchFts'").Any())
        {
            using var rebuild=db.Database.BeginTransaction();
            db.Database.ExecuteSqlRaw("CREATE VIRTUAL TABLE SearchFts USING fts5(PaperId UNINDEXED, Title, Authors, Identifiers, Notes, tokenize='trigram')");
            db.Database.ExecuteSqlRaw("INSERT INTO SearchFts(rowid,PaperId,Title,Authors,Identifiers,Notes) SELECT * FROM IndexedDocument");
            rebuild.Commit();
        }
        db.Database.ExecuteSqlRaw("INSERT INTO SearchFts(SearchFts) VALUES('integrity-check')");
        if (Paths.Sample && !db.Project.Any() && !File.Exists(Inside(".restored")))
        {
            db.Project.AddRange(new Project { Name = "扩散模型" }, new Project { Name = "模型安全" });
            db.SaveChanges();
        }
        Directory.CreateDirectory(Inside("objects"));
        Directory.CreateDirectory(Inside("staging"));
        RecoverPresentationPurges(db);
    }

    private async Task<T> RunAsync<T>(Func<Catalog, T> operation, bool write, CancellationToken token = default)
    {
        var gate = write ? writer : readers;
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                using var db = new Catalog(connection);
                if (!write) return operation(db);
                using var transaction = db.Database.BeginTransaction();
                var result = operation(db);
                db.SaveChanges();
                transaction.Commit();
                return result;
            }, token).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    public void Dispose()
    {
        lease.Dispose();
        session?.Dispose();
        writer.Dispose();
        readers.Dispose();
        slots.Dispose();
        commit.Dispose();
        taskHistoryGate.Dispose();
    }
}
