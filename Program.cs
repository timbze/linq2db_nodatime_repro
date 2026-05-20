using LinqToDB;
using LinqToDB.Data;
using LinqToDB.DataProvider.PostgreSQL;
using LinqToDB.Expressions;
using LinqToDB.Mapping;
using LinqToDB.SqlQuery;
using NodaTime;
using Npgsql;

// ──────────────────────────────────────────────────────────────────────────────
// REPRO: linq2db v6 cannot resolve Instant? parameter type when used with
// [Sql.Expression] (e.g. COALESCE). Works fine in v5.
//
// Error in v6:  "The LINQ expression '...fromDate' could not be converted to SQL."
// Root cause:   linq2db v6 needs explicit data type registration for nullable
//               NodaTime types when the parameter is compared against a custom
//               SQL expression (not a direct column reference).
//
// Direct column comparisons (e.ClosedAt >= fromDate) work because linq2db can
// infer the parameter type from column metadata. But [Sql.Expression] results
// are opaque to the type resolver.
// ──────────────────────────────────────────────────────────────────────────────

var connectionString = "Server=localhost;Port=5432;Database=test;User Id=postgres; Password=abcde;";

var dsBuilder = new NpgsqlDataSourceBuilder(connectionString);
dsBuilder.UseNodaTime();
var dataSource = dsBuilder.Build();

var ms = new MappingSchema();

// ┌─────────────────────────────────────────────────────────────────────────────┐
// │ WORKAROUND: Uncomment to fix in v6. Not needed in v5.                      │
// └─────────────────────────────────────────────────────────────────────────────┘
// ms.SetDataType(typeof(Instant?), new SqlDataType(DataType.DateTimeOffset, typeof(Instant?)));

var dataProvider = PostgreSQLTools.GetDataProvider(PostgreSQLVersion.v15);
var dataOptions = new DataOptions()
    .UseMappingSchema(ms)
    .UseConnectionFactory(dataProvider, _ => dataSource.CreateConnection());

// ── Setup ────────────────────────────────────────────────────────────────────
using (var db = new DataConnection(dataOptions))
{
    db.Execute("DROP TABLE IF EXISTS test_events");
    db.Execute("""
        CREATE TABLE test_events (
            id          UUID PRIMARY KEY DEFAULT gen_random_uuid(),
            name        TEXT NOT NULL,
            closed_at   TIMESTAMPTZ NULL,
            created_at  TIMESTAMPTZ NOT NULL DEFAULT now()
        )
    """);

    var now = SystemClock.Instance.GetCurrentInstant();
    db.GetTable<TestEvent>().Insert(() => new TestEvent
    {
        Id = Guid.NewGuid(),
        Name = "Open event",
        ClosedAt = null,
        CreatedAt = now
    });
    db.GetTable<TestEvent>().Insert(() => new TestEvent
    {
        Id = Guid.NewGuid(),
        Name = "Closed event",
        ClosedAt = now - Duration.FromHours(1),
        CreatedAt = now - Duration.FromHours(2)
    });

    Console.WriteLine("Test data inserted.\n");
}

// ── Query ────────────────────────────────────────────────────────────────────
using (var db = new DataConnection(dataOptions))
{
    Instant? fromDate = SystemClock.Instance.GetCurrentInstant() - Duration.FromDays(7);

    try
    {
        // This uses a [Sql.Expression] returning Instant?, then compares with Instant? param.
        // Fails in v6, works in v5.
        var results = db.GetTable<TestEvent>()
            .Where(e => e.ClosedAt.Coalesce(e.CreatedAt) >= fromDate)
            .ToList();

        Console.WriteLine($"Query succeeded — {results.Count} row(s):");
        foreach (var r in results)
            Console.WriteLine($"  {r.Name} (ClosedAt={r.ClosedAt})");
    }
    catch (Exception ex)
    {
        Console.WriteLine("QUERY FAILED (expected in v6 without workaround):");
        Console.WriteLine(ex.GetBaseException().Message);
        Console.WriteLine("\n→ Uncomment the SetDataType line to fix.");
    }
}

// ──────────────────────────────────────────────────────────────────────────────

[Table("test_events")]
public class TestEvent
{
    [Column("id"), PrimaryKey]
    public Guid Id { get; set; }

    [Column("name")]
    public string Name { get; set; } = "";

    [Column("closed_at"), Nullable]
    public Instant? ClosedAt { get; set; }

    [Column("created_at")]
    public Instant CreatedAt { get; set; }
}

public static class DbExtensions
{
    [Sql.Expression("coalesce({0},{1})", ServerSideOnly = true)]
    public static Instant? Coalesce(this Instant? obj1, Instant obj2) =>
        throw new NotImplementedException();
}
