using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using static FluentSpecifications.EntityFrameworkCore.Tests.TenantDatabase;

namespace FluentSpecifications.EntityFrameworkCore.Tests;

internal enum AccountKind
{
    Standard,
    Premium
}

internal readonly record struct CustomerId(int Value);

internal sealed class Account
{
    public int Id { get; set; }

    public int TenantId { get; set; }

    public string Name { get; set; } = "";

    public DateTime OpenedAt { get; set; }

    public AccountKind Kind { get; set; }

    public CustomerId CustomerId { get; set; }

    public int? CreditLimit { get; set; }

    public List<Invoice> Invoices { get; } = [];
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
        modelBuilder.Entity<Account>()
            .Property(account => account.CustomerId)
            .HasConversion(id => id.Value, value => new CustomerId(value));
        modelBuilder.Entity<Account>()
            .HasMany(account => account.Invoices)
            .WithOne()
            .HasForeignKey(invoice => invoice.AccountId);
        modelBuilder.HasDbFunction(() => InvoicesFor(default));
    }
}

/// <summary>Two tenants with one account each. The context belongs to the first.</summary>
internal sealed class TenantDatabase : IAsyncDisposable
{
    public const int OwnTenant = 1;
    public const int OtherTenant = 2;
    public const int OwnAccountId = 1;
    public const int OtherAccountId = 2;
    public const string OwnAccountName = "own";
    public const string TenantFilter = "tenant";

    public static readonly CustomerId OwnCustomer = new(7);

    public static readonly DateTime Opened = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly DbConnection? _connection;

    private TenantDatabase(DbConnection? connection, TenantDbContext context, CommandLog commands)
    {
        _connection = connection;
        Context = context;
        Commands = commands;
    }

    public TenantDbContext Context { get; }

    public CommandLog Commands { get; }

    public static async Task<TenantDatabase> CreateAsync(bool isGuarded = true)
    {
        var connection = new SqliteConnection("Filename=:memory:");
        await connection.OpenAsync();
        var database = Over(connection, options => options.UseSqlite(connection), isGuarded);
        await database.SeedAsync();
        return database;
    }

    public static TenantDatabase Over(
        DbConnection? connection,
        Action<DbContextOptionsBuilder> useProvider,
        bool isGuarded)
    {
        var commands = new CommandLog();
        var options = new DbContextOptionsBuilder<TenantDbContext>().AddInterceptors(commands);
        useProvider(options);
        if (isGuarded)
        {
            options.UseSpecificationQueryFilterGuard();
        }

        return new TenantDatabase(
            connection,
            new TenantDbContext((DbContextOptions<TenantDbContext>)options.Options),
            commands);
    }

    public async Task SeedAsync()
    {
        await Context.Database.EnsureCreatedAsync();
        Context.AddRange(
            new Account
            {
                Id = OwnAccountId,
                TenantId = OwnTenant,
                Name = OwnAccountName,
                OpenedAt = Opened,
                Kind = AccountKind.Premium,
                CustomerId = OwnCustomer,
                CreditLimit = 10
            },
            new Account { Id = OtherAccountId, TenantId = OtherTenant, OpenedAt = Opened },
            new Invoice { Id = 1, AccountId = OwnAccountId });
        await Context.SaveChangesAsync();
        Context.ChangeTracker.Clear();
        Commands.Reset();
    }

    public async ValueTask DisposeAsync()
    {
        await Context.DisposeAsync();
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }
    }
}
