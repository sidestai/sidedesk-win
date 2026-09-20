using System.Linq;
using Microsoft.Data.Sqlite;
using SideDesk.Services;
using Xunit;

namespace SideDesk.Tests
{
    /// <summary>本地 SQLite 谱系迁移：旧表改名 / 补列幂等 / EnsureSchema 可重入（内存库隔离，不触真实数据目录）</summary>
    public class LocalDbSchemaTests
    {
        private static SqliteConnection OpenMem()
        {
            var conn = new SqliteConnection("Data Source=:memory:");
            conn.Open();
            return conn;
        }

        private static int TableCount(SqliteConnection conn, string table)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name=$t";
            cmd.Parameters.AddWithValue("$t", table);
            return System.Convert.ToInt32(cmd.ExecuteScalar());
        }

        [Fact]
        public void RenameLegacyTable_RenamesAndKeepsData()
        {
            using var conn = OpenMem();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "CREATE TABLE sidedesk_bar (id INTEGER PRIMARY KEY, title TEXT); INSERT INTO sidedesk_bar(title) VALUES('我的侧栏')";
                cmd.ExecuteNonQuery();
            }

            LocalDbService.RenameLegacyTable(conn, "sidedesk_bar", "local_bar");

            Assert.Equal(0, TableCount(conn, "sidedesk_bar"));
            Assert.Equal(1, TableCount(conn, "local_bar"));
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT title FROM local_bar";
                Assert.Equal("我的侧栏", cmd.ExecuteScalar());
            }
        }

        [Fact]
        public void RenameLegacyTable_MissingSource_NoThrow()
        {
            using var conn = OpenMem();
            LocalDbService.RenameLegacyTable(conn, "never_existed", "local_bar");
            Assert.Equal(0, TableCount(conn, "local_bar"));
        }

        [Fact]
        public void AddColumnIfMissing_AddsOnce_IdempotentOnRerun()
        {
            using var conn = OpenMem();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "CREATE TABLE local_item (id INTEGER PRIMARY KEY)";
                cmd.ExecuteNonQuery();
            }

            LocalDbService.AddColumnIfMissing(conn, "local_item", "corp_id", "TEXT");
            LocalDbService.AddColumnIfMissing(conn, "local_item", "corp_id", "TEXT"); // 二次迁移场景

            using var inspect = conn.CreateCommand();
            inspect.CommandText = "SELECT COUNT(*) FROM pragma_table_info('local_item') WHERE name='corp_id'";
            Assert.Equal(1, System.Convert.ToInt32(inspect.ExecuteScalar()));
        }

        [Fact]
        public void EnsureSchema_RunnableTwice_Idempotent()
        {
            using var conn = OpenMem();
            LocalDbService.EnsureSchema(conn);
            int tablesAfterFirst = CountAllTables(conn);
            Assert.True(tablesAfterFirst > 0, "EnsureSchema 应建出 local_* 表");

            LocalDbService.EnsureSchema(conn);
            Assert.Equal(tablesAfterFirst, CountAllTables(conn));
        }

        private static int CountAllTables(SqliteConnection conn)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name LIKE 'local_%'";
            return System.Convert.ToInt32(cmd.ExecuteScalar());
        }
    }
}
