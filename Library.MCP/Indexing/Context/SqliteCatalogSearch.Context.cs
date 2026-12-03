using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Library.MCP.Indexing;

internal sealed partial class SqliteCatalogSearch
{
    // Called while constructing the snapshot, before the shared connection is published.
    internal void IndexContext(IReadOnlyList<ContextSearch.Row> rows)
    {
        using var transaction = _connection.BeginTransaction();
        using var command = _connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE VIRTUAL TABLE context_fts USING fts5(
                note_id UNINDEXED, section_id UNINDEXED, title, heading, aliases, description, body,
                tokenize = 'unicode61 remove_diacritics 0 tokenchars ''_.''')
            """;
        command.ExecuteNonQuery();
        command.CommandText = """
            INSERT INTO context_fts(rowid,note_id,section_id,title,heading,aliases,description,body)
            VALUES($id,$note,$section,$title,$heading,$aliases,$description,$body)
            """;
        var id = command.Parameters.Add("$id", SqliteType.Integer);
        var note = command.Parameters.Add("$note", SqliteType.Text);
        var section = command.Parameters.Add("$section", SqliteType.Text);
        var title = command.Parameters.Add("$title", SqliteType.Text);
        var heading = command.Parameters.Add("$heading", SqliteType.Text);
        var aliases = command.Parameters.Add("$aliases", SqliteType.Text);
        var description = command.Parameters.Add("$description", SqliteType.Text);
        var body = command.Parameters.Add("$body", SqliteType.Text);
        command.Prepare();
        for (int i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var fields = ContextSearch.SearchFields(row);
            id.Value = i + 1;
            note.Value = row.Note.Id;
            section.Value = row.Section.Id;
            title.Value = fields.Title;
            heading.Value = fields.Heading;
            aliases.Value = fields.Aliases;
            description.Value = fields.Description;
            body.Value = fields.Body;
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    internal List<Hit> RankContext(string[] terms)
    {
        var match = string.Join(" OR ", terms.Select(term => $"\"{term}\""));
        lock (_gate)
        {
            using var db = new SearchContext(_options);
            return db.Database.SqlQuery<Hit>($"""
                SELECT rowid - 1 AS Row, -bm25(context_fts,0,0,10,5,8,4,1) AS Score
                FROM context_fts WHERE context_fts MATCH {match}
                """).ToList();
        }
    }
}
