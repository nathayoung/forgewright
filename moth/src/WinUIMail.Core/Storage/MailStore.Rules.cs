using Microsoft.Data.Sqlite;
using WinUIMail.Core.Mail;

namespace WinUIMail.Core.Storage;

// Rules.
public sealed partial class MailStore
{
    public async Task<IReadOnlyList<MailRule>> GetRulesAsync(CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT * FROM rules ORDER BY sort_order, id;";
        var list = new List<MailRule>();
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            string? Text(string column) => r.IsDBNull(r.GetOrdinal(column)) ? null : r.GetString(r.GetOrdinal(column));
            bool Flag(string column) => r.GetInt32(r.GetOrdinal(column)) != 0;
            list.Add(new MailRule
            {
                Id = r.GetInt64(r.GetOrdinal("id")),
                Name = r.GetString(r.GetOrdinal("name")),
                Enabled = Flag("enabled"),
                AccountId = Text("account_id") is { } a ? Guid.Parse(a) : null,
                FromContains = Text("from_contains"),
                ToContains = Text("to_contains"),
                SubjectContains = Text("subject_contains"),
                MoveToFolder = Text("move_to_folder"),
                MarkRead = Flag("mark_read"),
                Flag = Flag("flag"),
                Delete = Flag("delete_message"),
                StopAfter = Flag("stop_after"),
                Order = r.GetInt32(r.GetOrdinal("sort_order")),
            });
        }

        return list;
    }

    /// <summary>Adds the rule (Id 0) or updates it. Returns it with its id.</summary>
    public async Task<MailRule> SaveRuleAsync(MailRule rule, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = rule.Id == 0
            ? """
              INSERT INTO rules (name, enabled, account_id, from_contains, to_contains, subject_contains, move_to_folder,
                  mark_read, flag, delete_message, stop_after, sort_order)
              VALUES ($name, $en, $a, $from, $to, $subj, $move, $read, $flag, $del, $stop,
                  COALESCE((SELECT MAX(sort_order) + 1 FROM rules), 0));
              SELECT last_insert_rowid();
              """
            : """
              UPDATE rules SET name = $name, enabled = $en, account_id = $a, from_contains = $from, to_contains = $to,
                  subject_contains = $subj, move_to_folder = $move, mark_read = $read, flag = $flag,
                  delete_message = $del, stop_after = $stop
              WHERE id = $id;
              SELECT $id;
              """;
        static object Text(string? v) => string.IsNullOrWhiteSpace(v) ? DBNull.Value : v.Trim();
        cmd.Parameters.AddWithValue("$id", rule.Id);
        cmd.Parameters.AddWithValue("$name", rule.Name.Trim());
        cmd.Parameters.AddWithValue("$en", rule.Enabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$a", (object?)rule.AccountId?.ToString() ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$from", Text(rule.FromContains));
        cmd.Parameters.AddWithValue("$to", Text(rule.ToContains));
        cmd.Parameters.AddWithValue("$subj", Text(rule.SubjectContains));
        cmd.Parameters.AddWithValue("$move", Text(rule.MoveToFolder));
        cmd.Parameters.AddWithValue("$read", rule.MarkRead ? 1 : 0);
        cmd.Parameters.AddWithValue("$flag", rule.Flag ? 1 : 0);
        cmd.Parameters.AddWithValue("$del", rule.Delete ? 1 : 0);
        cmd.Parameters.AddWithValue("$stop", rule.StopAfter ? 1 : 0);
        var id = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
        return (await GetRulesAsync(ct).ConfigureAwait(false)).First(r => r.Id == id);
    }

    public async Task DeleteRuleAsync(long id, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = db.CreateCommand();
        cmd.CommandText = "DELETE FROM rules WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Puts the rules in this order (ids first to last).</summary>
    public async Task ReorderRulesAsync(IReadOnlyList<long> ids, CancellationToken ct = default)
    {
        await using var db = await OpenAsync(ct).ConfigureAwait(false);
        await using var tx = (SqliteTransaction)await db.BeginTransactionAsync(ct).ConfigureAwait(false);
        for (var i = 0; i < ids.Count; i++)
        {
            await using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE rules SET sort_order = $o WHERE id = $id;";
            cmd.Parameters.AddWithValue("$o", i);
            cmd.Parameters.AddWithValue("$id", ids[i]);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await tx.CommitAsync(ct).ConfigureAwait(false);
    }
}
