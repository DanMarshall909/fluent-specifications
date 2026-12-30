using System.Data.Common;
using System.Linq.Expressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace FluentSpecifications.EntityFrameworkCore.Tests;

public sealed class TenantIsolationTests
{
    private const int OwnTenant = 1;
    private const int OtherTenant = 2;
    private const int OwnAccountId = 1;
    private const int OtherAccountId = 2;
    private const string TenantFilter = "tenant";
    private const string BypassRuleId = "account.bypass";

    public static TheoryData<string> BypassRoutes => new(
        "captured query",
        "named filter overload",
        "inline call",
        "context property",
        "helper method",
        "query typed as IEnumerable",
        "materialized inside the rule",
        "nested lambda",
        "composed captured query",
        "captured expression",
        "captured array element");

    [Theory]
    [MemberData(nameof(BypassRoutes))]
    public async Task A_rule_that_ignores_query_filters_is_refused_before_any_command(string route)
    {
        await using var database = await TenantDatabase.CreateAsync();
        var repository = new EntityFrameworkRepository<Account>(database.Context);
        var rule = Spec.Define(BypassRuleId, "Bypass", Bypass(route, database.Context));
        database.Commands.Reset();

        var exception = await Assert.ThrowsAsync<SpecificationTranslationException>(() =>
            repository.ListAsync(rule));

        var error = Assert.Single(exception.Errors);
        Assert.Equal(EntityFrameworkTranslationErrorCodes.QueryFilterBypass, error.Code);
        Assert.Equal(BypassRuleId, error.RuleId);
        Assert.Equal("$", error.NodePath);
        Assert.Equal(0, database.Commands.ReaderExecutions);
    }

    [Fact]
    public async Task Every_repository_operation_refuses_the_bypass_and_names_its_node_path()
    {
        await using var database = await TenantDatabase.CreateAsync();
        var repository = new EntityFrameworkRepository<Account>(database.Context);
        var bypass = Spec.Define(
            BypassRuleId,
            "Bypass",
            Bypass("captured query", database.Context));
        var rule = Spec.Always<Account>().AndNot(bypass.Named("account.wrapper", "Wrapper"));
        var search = Search.Matching(rule)
            .Sorted.By[SearchField.Define<Account, int>("Id", account => account.Id)].Asc
            .Page(1).OfSize(10);
        database.Commands.Reset();

        foreach (var operation in new Func<Task>[]
        {
            () => repository.ListAsync(rule),
            () => repository.ListAsync(search),
            () => repository.PageAsync(search),
            () => repository.AnyAsync(rule),
            () => repository.AnyAsync(search),
            () => repository.CountAsync(rule),
            () => repository.CountAsync(search)
        })
        {
            var exception = await Assert.ThrowsAsync<SpecificationTranslationException>(operation);
            Assert.Equal("$.right.not.rule", Assert.Single(exception.Errors).NodePath);
        }

        Assert.False(new RelationalSpecTranslator<Account>(database.Context).Prepare(rule).IsSuccess);
        Assert.Equal(0, database.Commands.ReaderExecutions);
    }

    [Fact]
    public async Task A_sort_that_ignores_query_filters_is_refused_before_any_command()
    {
        await using var database = await TenantDatabase.CreateAsync();
        var context = database.Context;
        var repository = new EntityFrameworkRepository<Account>(context);
        var smuggled = context.Accounts.IgnoreQueryFilters();
        var search = Search.All<Account>()
            .Sorted.By[SearchField.Define<Account, int>("Id", account => account.Id)].Asc
            .Then.By[SearchField.Define<Account, int>(
                "Peers",
                account => smuggled.Count(peer => peer.Id == account.Id))].Asc
            .Page(1).OfSize(10);
        database.Commands.Reset();

        var exception = await Assert.ThrowsAsync<SpecificationTranslationException>(() =>
            repository.PageAsync(search));

        var error = Assert.Single(exception.Errors);
        Assert.Equal(EntityFrameworkTranslationErrorCodes.QueryFilterBypass, error.Code);
        Assert.Equal("$.sort[1]", error.NodePath);
        Assert.Null(error.RuleId);
        Assert.Equal(0, database.Commands.ReaderExecutions);
    }

    [Fact]
    public async Task A_correlated_subquery_over_another_set_still_works_inside_the_tenant()
    {
        await using var database = await TenantDatabase.CreateAsync();
        var context = database.Context;
        var repository = new EntityFrameworkRepository<Account>(context);
        var invoiced = Spec.Define<Account>(
            "account.invoiced",
            "Invoiced",
            account => context.Invoices.Any(invoice => invoice.AccountId == account.Id));
        var recent = context.Invoices.Where(invoice => invoice.Id > 0);
        var invoicedRecently = Spec.Define<Account>(
            "account.invoiced-recently",
            "Invoiced recently",
            account => recent.Any(invoice => invoice.AccountId == account.Id));

        Assert.Equal([OwnAccountId], (await repository.ListAsync(invoiced)).Select(a => a.Id));
        Assert.Equal([OwnAccountId], (await repository.ListAsync(invoicedRecently)).Select(a => a.Id));
    }

    [Fact]
    public async Task Raw_sql_inside_a_rule_does_not_remove_the_tenant_filter()
    {
        await using var database = await TenantDatabase.CreateAsync();
        var context = database.Context;
        var repository = new EntityFrameworkRepository<Account>(context);
        var raw = Spec.Define<Account>(
            "account.raw",
            "Raw",
            account => context.Accounts
                .FromSqlRaw("SELECT * FROM Accounts")
                .Any(peer => peer.Id == account.Id));

        Assert.Equal([OwnAccountId], (await repository.ListAsync(raw)).Select(a => a.Id));
    }

    private static Expression<Func<Account, bool>> Bypass(string route, TenantDbContext context)
    {
        var smuggled = context.Accounts.IgnoreQueryFilters();
        var named = context.Accounts.IgnoreQueryFilters([TenantFilter]);
        IEnumerable<Account> disguised = smuggled;
        var queries = new[] { smuggled };
        Expression<Func<Account, bool>> everyone =
            account => context.Accounts.IgnoreQueryFilters().Any(peer => peer.Id == account.Id);

        return route switch
        {
            "captured query" => account => smuggled.Any(peer => peer.Id == account.Id),
            "named filter overload" => account => named.Any(peer => peer.Id == account.Id),
            "inline call" => everyone,
            "context property" => account => context.Unfiltered.Any(peer => peer.Id == account.Id),
            "helper method" => account => Unfiltered(context).Any(peer => peer.Id == account.Id),
            "query typed as IEnumerable" => account => disguised.Any(peer => peer.Id == account.Id),
            "materialized inside the rule" =>
                account => smuggled.Select(peer => peer.Id).ToList().Contains(account.Id),
            "nested lambda" => account => context.Invoices.Any(invoice =>
                smuggled.Any(peer => peer.Id == invoice.AccountId && peer.Id == account.Id)),
            "composed captured query" => account => context.Accounts
                .Where(peer => smuggled.Any(other => other.Id == peer.Id))
                .Any(peer => peer.Id == account.Id),
            "captured expression" => account => context.Accounts.Any(everyone),
            "captured array element" => account => queries[0].Any(peer => peer.Id == account.Id),
            _ => throw new ArgumentOutOfRangeException(nameof(route))
        };
    }

    private static IQueryable<Account> Unfiltered(TenantDbContext context) =>
        context.Accounts.IgnoreQueryFilters();

    public sealed class Account
    {
        public int Id { get; set; }

        public int TenantId { get; set; }
    }

    public sealed class Invoice
    {
        public int Id { get; set; }

        public int AccountId { get; set; }
    }

    private sealed class TenantDbContext(DbContextOptions<TenantDbContext> options) : DbContext(options)
    {
        public DbSet<Account> Accounts => Set<Account>();

        public DbSet<Invoice> Invoices => Set<Invoice>();

        public IQueryable<Account> Unfiltered => Set<Account>().IgnoreQueryFilters();

        private int CurrentTenant { get; } = OwnTenant;

        protected override void OnModelCreating(ModelBuilder modelBuilder) =>
            modelBuilder.Entity<Account>()
                .HasQueryFilter(TenantFilter, account => account.TenantId == CurrentTenant);
    }

    private sealed class TenantDatabase : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;

        private TenantDatabase(SqliteConnection connection, TenantDbContext context, Counter commands)
        {
            _connection = connection;
            Context = context;
            Commands = commands;
        }

        public TenantDbContext Context { get; }

        public Counter Commands { get; }

        public static async Task<TenantDatabase> CreateAsync()
        {
            var connection = new SqliteConnection("Filename=:memory:");
            await connection.OpenAsync();
            var commands = new Counter();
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

    private sealed class Counter : DbCommandInterceptor
    {
        public int ReaderExecutions { get; private set; }

        public void Reset() => ReaderExecutions = 0;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            ReaderExecutions++;
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
