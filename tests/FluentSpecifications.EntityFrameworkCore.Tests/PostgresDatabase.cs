using Microsoft.EntityFrameworkCore;
using Xunit;

namespace FluentSpecifications.EntityFrameworkCore.Tests;

/// <summary>
/// The tenant database on a PostgreSQL server named by an environment variable. The tests own the
/// database in the connection string and recreate it.
/// </summary>
internal static class PostgresDatabase
{
    public const string ConnectionVariable = "FLUENT_SPECIFICATIONS_POSTGRES";

    public const string SkipReason =
        $"Set {ConnectionVariable} to a PostgreSQL connection string for a disposable database to run this test.";

    // The tests only read, so they share one database.
    private static readonly Lazy<Task> Created = new(CreateAsync);

    public static string? ConnectionString => Environment.GetEnvironmentVariable(ConnectionVariable);

    public static async Task<TenantDatabase> OpenAsync(bool isGuarded)
    {
        await Created.Value;
        return Connect(isGuarded);
    }

    private static TenantDatabase Connect(bool isGuarded) => TenantDatabase.Over(
        connection: null,
        options => options.UseNpgsql(ConnectionString),
        isGuarded);

    private static async Task CreateAsync()
    {
        await using var database = Connect(isGuarded: false);
        await database.Context.Database.EnsureDeletedAsync();
        await database.SeedAsync();
        await database.Context.Database.ExecuteSqlRawAsync(
            $$"""
            CREATE FUNCTION "{{nameof(TenantDbContext.InvoicesFor)}}"(account integer) RETURNS SETOF "Invoices"
            LANGUAGE sql AS 'SELECT * FROM "Invoices" WHERE "AccountId" = account'
            """);
    }
}

/// <summary>A fact that is reported as skipped when no PostgreSQL server is configured.</summary>
internal sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute() =>
        Skip = PostgresDatabase.ConnectionString is null ? PostgresDatabase.SkipReason : null;
}

/// <summary>A theory that is reported as skipped when no PostgreSQL server is configured.</summary>
internal sealed class PostgresTheoryAttribute : TheoryAttribute
{
    public PostgresTheoryAttribute() =>
        Skip = PostgresDatabase.ConnectionString is null ? PostgresDatabase.SkipReason : null;
}
