using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using static FluentSpecifications.EntityFrameworkCore.Tests.TenantDatabase;

namespace FluentSpecifications.EntityFrameworkCore.Tests;

internal sealed class Account
{
    public int Id { get; set; }

    public int TenantId { get; set; }
}

internal sealed class Invoice
{
    public int Id { get; set; }

    public int AccountId { get; set; }
}

internal sealed class TenantDbContext(DbContextOptions<TenantDbContext> options) : DbContext(options)
{
    public DbSet<Account> Accounts => Set<Account>();

    public DbSet<Invoice> Invoices => Set<Invoice>();

    public IQueryable<Account> Unfiltered => Set<Account>().IgnoreQueryFilters();

    public IQueryable<Invoice> InvoicesFor(int accountId) =>
        FromExpression(() => InvoicesFor(accountId));

    private int CurrentTenant { get; } = OwnTenant;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Account>()
            .HasQueryFilter(TenantFilter, account => account.TenantId == CurrentTenant);
        modelBuilder.HasDbFunction(() => InvoicesFor(default));
    }
}

internal sealed class TenantDatabase : IAsyncDisposable
{
    public const int OwnTenant = 1;
    public const int OtherTenant = 2;
    public const int OwnAccountId = 1;
    public const int OtherAccountId = 2;
    public const string TenantFilter = "tenant";

    private readonly SqliteConnection _connection;

    private TenantDatabase(SqliteConnection connection, TenantDbContext context, CommandLog commands)
    {
        _connection = connection;
        Context = context;
        Commands = commands;
    }

    public TenantDbContext Context { get; }

    public CommandLog Commands { get; }

    public static async Task<TenantDatabase> CreateAsync()
    {
        var connection = new SqliteConnection("Filename=:memory:");
        await connection.OpenAsync();
        var commands = new CommandLog();
        var context = new TenantDbContext(new DbContextOptionsBuilder<TenantDbContext>()
            .UseSqlite(connection)
            .AddInterceptors(commands)
            .Options);
        await context.Database.EnsureCreatedAsync();
        context.AddRange(
            new Account { Id = OwnAccountId, TenantId = OwnTenant },
            new Account { Id = OtherAccountId, TenantId = OtherTenant },
            new Invoice { Id = 1, AccountId = OwnAccountId });
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        return new TenantDatabase(connection, context, commands);
    }

    public async ValueTask DisposeAsync()
    {
        await Context.DisposeAsync();
        await _connection.DisposeAsync();
    }
}
