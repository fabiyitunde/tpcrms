using CRMS.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.EntityFrameworkCore.Storage;
using Testcontainers.MySql;

namespace CRMS.Infrastructure.Tests.RealDb;

/// <summary>
/// A real MySQL 8 in Docker with the CRMS schema, for the concurrency tests CRMS-LR-020 gate G3 asks
/// for: unique indexes, row locks and concurrency tokens behave as they do in production only on the
/// real engine, not on the in-memory provider.
/// <para>
/// The schema is built the way production builds it, by applying every migration. Changes to the model
/// that no migration carries yet (a branch waiting for the combined migration) are then applied from
/// the model itself, so a test can run before its migration exists; once the migration is in, that
/// step finds nothing to do.
/// </para>
/// <para>
/// The tests run only when CRMS_REALDB_TESTS=1; otherwise, or when Docker is not running, the fixture
/// records why and every test using it is skipped rather than failed.
/// </para>
/// </summary>
public sealed class MySqlRealDbFixture : IAsyncLifetime
{
    private MySqlContainer? _container;

    public string? ConnectionString { get; private set; }

    /// <summary>Why the real-database tests cannot run here; null when they can.</summary>
    public string? SkipReason { get; private set; }

    /// <summary>The model changes applied on top of the migrations, for diagnosing a failed start.</summary>
    public IReadOnlyList<string> UnmigratedOperations { get; private set; } = [];

    private static readonly MySqlServerVersion ServerVersion = new(new Version(8, 0, 36));

    /// <summary>Set to 1 to let these tests start a MySQL container. Unset, they never touch Docker.</summary>
    public const string OptInVariable = "CRMS_REALDB_TESTS";

    public async Task InitializeAsync()
    {
        // Opt-in only: on a machine where Docker exhausts memory, even probing for it must not happen
        // during an ordinary test run. The same guards are checked by hand on the TEST environment
        // instead (docs/loan-repayment/test-environment-checks.md).
        if (Environment.GetEnvironmentVariable(OptInVariable) != "1")
        {
            SkipReason = $"Real-MySQL tests are off. Set {OptInVariable}=1 with Docker running to include them; " +
                         "otherwise use docs/loan-repayment/test-environment-checks.md on TEST.";
            return;
        }

        try
        {
            _container = new MySqlBuilder()
                .WithImage("mysql:8.0.36")
                .WithDatabase("crms_realdb")
                .WithUsername("root")
                .WithPassword("crms-realdb")
                .Build();
            await _container.StartAsync();
        }
        catch (Exception ex)
        {
            SkipReason = $"Docker is not available for the real-MySQL tests ({ex.GetType().Name}: {ex.Message.Split('\n')[0]}).";
            return;
        }

        ConnectionString = _container.GetConnectionString();
        await using var db = CreateContext();
        await db.Database.MigrateAsync();
        UnmigratedOperations = await ApplyUnmigratedModelAsync(db);
    }

    public CRMSDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<CRMSDbContext>()
            .UseMySql(ConnectionString ?? throw new InvalidOperationException(SkipReason ?? "The database is not started."), ServerVersion)
            .Options);

    /// <summary>
    /// Creates what the current model has and the last migration's snapshot does not: the same
    /// comparison <c>dotnet ef migrations add</c> makes, executed instead of written to a file.
    /// Only additive operations are applied, as the migrations rule requires.
    /// </summary>
    private static async Task<IReadOnlyList<string>> ApplyUnmigratedModelAsync(CRMSDbContext db)
    {
        // A fresh snapshot instance: MigrateAsync has already finalized the shared one's model, and a
        // finalized model cannot be finalized again.
        var shared = db.GetService<IMigrationsAssembly>().ModelSnapshot;
        if (shared is null) return [];
        IModel snapshot = ((ModelSnapshot)Activator.CreateInstance(shared.GetType())!).Model;
        if (snapshot is IMutableModel mutable) snapshot = mutable.FinalizeModel();
        snapshot = db.GetService<IModelRuntimeInitializer>().Initialize(snapshot);

        var current = db.GetService<IDesignTimeModel>().Model;
        var operations = db.GetService<IMigrationsModelDiffer>()
            .GetDifferences(snapshot.GetRelationalModel(), current.GetRelationalModel())
            .Where(op => op is CreateTableOperation or CreateIndexOperation or AddColumnOperation or AddForeignKeyOperation
                or AddUniqueConstraintOperation or EnsureSchemaOperation)
            .ToList();
        if (operations.Count == 0) return [];

        var commands = db.GetService<IMigrationsSqlGenerator>().Generate(operations, current);
        await db.GetService<IMigrationCommandExecutor>().ExecuteNonQueryAsync(commands, db.GetService<IRelationalConnection>());
        return operations.Select(Describe).ToList();
    }

    private static string Describe(MigrationOperation op) => op switch
    {
        CreateTableOperation t => $"create table {t.Name}",
        CreateIndexOperation i => $"create index {i.Name} on {i.Table}",
        AddColumnOperation c => $"add column {c.Table}.{c.Name}",
        AddForeignKeyOperation f => $"add foreign key {f.Name} on {f.Table}",
        _ => op.GetType().Name,
    };

    public async Task DisposeAsync()
    {
        if (_container is not null)
            await _container.DisposeAsync();
    }
}

[CollectionDefinition(Name)]
public sealed class MySqlRealDbCollection : ICollectionFixture<MySqlRealDbFixture>
{
    public const string Name = "Real MySQL";
}
