using Library.MCP.DataModels;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Library.MCP.Indexing;

internal sealed record SearchDocument(LibraryEntry Entry, string Name, string Signature, string Documentation,
    string Members, string? Obsolete)
{
    internal int Coverage(IReadOnlyList<string> terms) => terms.Count(t =>
        Contains(Name, t) || Contains(Signature, t) || Contains(Documentation, t) || Contains(Members, t));

    internal double Score(IReadOnlyList<string> terms) => terms.Sum(t =>
        (Contains(Name, t) ? 5 : 0) + (Contains(Signature, t) ? 3 : 0) +
        (Contains(Documentation, t) ? 1 : 0) + (Contains(Members, t) ? 1 : 0));

    private static bool Contains(string text, string term) => text.Contains(term, StringComparison.OrdinalIgnoreCase);
}

internal sealed class SearchContext(DbContextOptions<SearchContext> options) : DbContext(options);

[DbContext(typeof(SearchContext))]
[Migration("20261201000000_CreateCatalogSearch")]
internal sealed class CreateCatalogSearch : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql(
        "CREATE VIRTUAL TABLE catalog USING fts5(name, signature, documentation, members, tokenize='trigram')");
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("DROP TABLE catalog");
}

// One private database per immutable library snapshot. Serialize access to its single connection.
internal sealed partial class SqliteCatalogSearch : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:;Pooling=False");
    private readonly DbContextOptions<SearchContext> _options;
    private readonly object _gate = new();

    internal SqliteCatalogSearch(IReadOnlyList<SearchDocument> documents)
    {
        _options = new DbContextOptionsBuilder<SearchContext>().UseSqlite(_connection).Options;
        try
        {
            _connection.Open();
            using var db = new SearchContext(_options);
            db.Database.Migrate();
            using var tx = _connection.BeginTransaction();
            using var insert = _connection.CreateCommand();
            insert.Transaction = tx;
            insert.CommandText = "INSERT INTO catalog(rowid,name,signature,documentation,members) VALUES($id,$name,$sig,$doc,$members)";
            var id = insert.Parameters.Add("$id", SqliteType.Integer);
            var name = insert.Parameters.Add("$name", SqliteType.Text);
            var sig = insert.Parameters.Add("$sig", SqliteType.Text);
            var doc = insert.Parameters.Add("$doc", SqliteType.Text);
            var members = insert.Parameters.Add("$members", SqliteType.Text);
            insert.Prepare();
            for (var i = 0; i < documents.Count; i++)
            {
                var row = documents[i];
                id.Value = i + 1;
                name.Value = row.Name;
                sig.Value = row.Signature;
                doc.Value = row.Documentation;
                members.Value = row.Members;
                insert.ExecuteNonQuery();
            }
            tx.Commit();
        }
        catch
        {
            _connection.Dispose();
            throw;
        }
    }

    internal sealed record Hit(int Row, double Score);

    // The trigram tokenizer cannot match shorter terms.
    internal const int MinimumTermLength = 3;

    internal static bool CanRank(IReadOnlyList<string> terms) =>
        terms.Count > 0 && terms.All(t => t.Length >= MinimumTermLength);

    internal List<Hit> Rank(IReadOnlyList<string> terms)
    {
        if (!CanRank(terms))
            throw new ArgumentException($"Every term must have at least {MinimumTermLength} characters.", nameof(terms));

        // Trigram phrases match case-insensitive substrings, like SearchDocument.Coverage. GetTerms emits only word characters.
        var match = string.Join(" OR ", terms.Select(term => $"\"{term}\""));
        lock (_gate)
        {
            using var db = new SearchContext(_options);
            return db.Database.SqlQuery<Hit>($"""
                SELECT rowid - 1 AS Row, -bm25(catalog,5,3,1,1) AS Score
                FROM catalog WHERE catalog MATCH {match}
                """).ToList();
        }
    }

    public void Dispose()
    {
        lock (_gate) _connection.Dispose();
    }
}
