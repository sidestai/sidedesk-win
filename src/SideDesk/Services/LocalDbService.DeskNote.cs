using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using SideDesk.Models;

namespace SideDesk.Services;

/// <summary>
/// 「记事」本地持久化（2026-10-05 自 LocalDbService.cs 拆出，ADR-0011）：独立表 local_desk_note。
/// 与便签的 local_sticky_note / local_global_note 同构，按 uid 存取。
/// </summary>
public static partial class LocalDbService
{
    private static void UpsertDeskNote(SqliteConnection conn, DeskNote n, string scope)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"INSERT INTO local_desk_note (uid, user_id, content, created_at, updated_at)
VALUES ($uid, $scope, $content, $created, $updated)
ON CONFLICT(uid) DO UPDATE SET user_id=excluded.user_id, content=excluded.content, updated_at=excluded.updated_at;";
        cmd.Parameters.AddWithValue("$uid", n.Id);
        cmd.Parameters.AddWithValue("$scope", scope);
        cmd.Parameters.AddWithValue("$content", n.Content);
        cmd.Parameters.AddWithValue("$created", n.CreatedAt.ToString("o"));
        cmd.Parameters.AddWithValue("$updated", n.UpdatedAt.ToString("o"));
        cmd.ExecuteNonQuery();
    }

    public static List<DeskNote> LoadDeskNotes()
    {
        var list = new List<DeskNote>();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT uid, content, created_at, updated_at FROM local_desk_note WHERE user_id=$scope";
        cmd.Parameters.AddWithValue("$scope", CurrentScope());
        using var rd = cmd.ExecuteReader();
        while (rd.Read())
        {
            var n = new DeskNote { Id = rd.GetString(0), Content = rd.IsDBNull(1) ? "" : rd.GetString(1) };
            if (!rd.IsDBNull(2) && DateTime.TryParse(rd.GetString(2), out var c)) n.CreatedAt = c;
            if (!rd.IsDBNull(3) && DateTime.TryParse(rd.GetString(3), out var u)) n.UpdatedAt = u;
            list.Add(n);
        }
        return list;
    }

    public static void SaveDeskNotes(IReadOnlyList<DeskNote> notes)
    {
        var scope = CurrentScope();
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        using (var del = conn.CreateCommand())
        {
            del.CommandText = "DELETE FROM local_desk_note WHERE user_id=$scope";
            del.Parameters.AddWithValue("$scope", scope);
            del.ExecuteNonQuery();
        }
        foreach (var n in notes)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"INSERT INTO local_desk_note (uid, user_id, content, created_at, updated_at)
VALUES ($uid, $scope, $content, $created, $updated);";
            cmd.Parameters.AddWithValue("$uid", n.Id);
            cmd.Parameters.AddWithValue("$scope", scope);
            cmd.Parameters.AddWithValue("$content", n.Content);
            cmd.Parameters.AddWithValue("$created", n.CreatedAt.ToString("o"));
            cmd.Parameters.AddWithValue("$updated", n.UpdatedAt.ToString("o"));
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }
}
