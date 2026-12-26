using Microsoft.Data.Sqlite;
using VRAMbo.Core.Platform;

namespace VRAMbo.Core.Tests;

public sealed class OldNameTests : IDisposable
{
    private readonly string _local = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"vrambo-tests-{Guid.NewGuid():N}")).FullName;

    private string Old(string file) => Path.Combine(_local, "RigWatch", file);
    private string New(string file) => Path.Combine(_local, "VRAMbo", file);

    public void Dispose() => Directory.Delete(_local, recursive: true);

    /// <summary>A database whose last rows are only in the -wal file, as after RigWatch was stopped by force.</summary>
    private void MakeOldData(int rows = 3)
    {
        Directory.CreateDirectory(Old(""));
        var live = Path.Combine(_local, "live.db");
        using (var c = new SqliteConnection($"Data Source={live};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0; CREATE TABLE t(x);";
            cmd.ExecuteNonQuery();
            for (var i = 0; i < rows; i++)
            {
                cmd.CommandText = $"INSERT INTO t VALUES({i})";
                cmd.ExecuteNonQuery();
            }
            // Copied while open, or closing would merge the -wal file into the database.
            foreach (var end in new[] { "", "-wal", "-shm" })
            {
                using var from = new FileStream(live + end, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var to = File.Create(Old("rigwatch.db" + end));
                from.CopyTo(to);
            }
        }
        File.WriteAllText(Old("settings.json"), "{\"mine\":1}");
        File.WriteAllText(Old("rigwatch.log"), "log");
    }

    private long CountRows()
    {
        using var c = new SqliteConnection($"Data Source={New("vrambo.db")};Pooling=False");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM t";
        return (long)cmd.ExecuteScalar()!;
    }

    [Fact]
    public void Everything_moves_including_rows_the_database_has_not_merged_yet()
    {
        MakeOldData();
        Assert.True(new FileInfo(Old("rigwatch.db-wal")).Length > 0);
        Assert.True(OldName.HasData(_local));

        OldName.MoveData(_local);

        Assert.Equal(3, CountRows());
        Assert.Equal("{\"mine\":1}", File.ReadAllText(New("settings.json")));
        Assert.True(File.Exists(New("vrambo.log")));
        Assert.False(Directory.Exists(Old("")));
        Assert.False(OldName.HasData(_local));
    }

    [Fact]
    public void A_move_that_was_cut_short_continues()
    {
        MakeOldData();
        Directory.CreateDirectory(New(""));
        File.Move(Old("settings.json"), New("settings.json"));
        Assert.True(OldName.HasData(_local));

        OldName.MoveData(_local);

        Assert.Equal(3, CountRows());
        Assert.Equal("{\"mine\":1}", File.ReadAllText(New("settings.json")));
    }

    [Fact]
    public void A_file_in_use_stops_the_move_and_leaves_the_database_in_place()
    {
        MakeOldData();
        using (new FileStream(Old("rigwatch.db"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            Assert.ThrowsAny<IOException>(() => OldName.MoveData(_local));

        Assert.True(File.Exists(Old("rigwatch.db")));
        Assert.False(File.Exists(New("vrambo.db")) || File.Exists(New("vrambo.db-wal")));
        Assert.True(OldName.HasData(_local));
        OldName.MoveData(_local);
        Assert.Equal(3, CountRows());
    }

    [Fact]
    public void An_existing_VRAMbo_history_is_never_replaced()
    {
        Assert.False(OldName.HasData(_local));
        MakeOldData();
        Directory.CreateDirectory(New(""));
        File.WriteAllText(New("vrambo.db"), "");
        Assert.False(OldName.HasData(_local));
    }
}
