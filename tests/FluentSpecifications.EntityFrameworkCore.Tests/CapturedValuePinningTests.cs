using System.Linq.Expressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;
using static FluentSpecifications.EntityFrameworkCore.Tests.TenantDatabase;
using static FluentSpecifications.EntityFrameworkCore.Tests.TenantRules;

namespace FluentSpecifications.EntityFrameworkCore.Tests;

public sealed class CapturedValuePinningTests
{
    private static readonly SearchField<Account> Id =
        SearchField.Define<Account, int>("Id", account => account.Id);

    private static readonly Dictionary<string, Func<IReadRepository<Account>, Spec<Account>, Task>> Operations = new()
    {
        ["ListAsync(rule)"] = (accounts, rule) => accounts.ListAsync(rule),
        ["ListAsync(search)"] = (accounts, rule) => accounts.ListAsync(Search.Matching(rule).Sorted.By[Id].Asc),
        ["PageAsync"] = (accounts, rule) =>
            accounts.PageAsync(Search.Matching(rule).Sorted.By[Id].Asc.Page(1).OfSize(10)),
        ["AnyAsync(rule)"] = (accounts, rule) => accounts.AnyAsync(rule),
        ["AnyAsync(search)"] = (accounts, rule) => accounts.AnyAsync(Search.Matching(rule)),
        ["CountAsync(rule)"] = (accounts, rule) => accounts.CountAsync(rule),
        ["CountAsync(search)"] = (accounts, rule) => accounts.CountAsync(Search.Matching(rule))
    };

    public static TheoryData<string, bool> OperationsInBothModes
    {
        get
        {
            var data = new TheoryData<string, bool>();
            foreach (var operation in Operations.Keys)
            {
                data.Add(operation, true);
                data.Add(operation, false);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(OperationsInBothModes))]
    public async Task A_getter_that_gives_a_query_runs_once_per_operation(string operation, bool isGuarded)
    {
        await using var database = await TenantDatabase.CreateAsync(isGuarded);
        var probe = new Probe { Source = database.Context.Accounts };
        var rule = Spec.Define<Account>(
            "account.twice",
            "Twice",
            account => probe.Counted.Any(peer => peer.Id == account.Id) &&
                probe.Counted.Any(peer => peer.TenantId == account.TenantId));

        await Operations[operation](Repository(database), rule.And(rule.Not.Not));

        Assert.Equal(1, probe.Invocations);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_getter_in_a_sort_runs_once_per_operation(bool isGuarded)
    {
        await using var database = await TenantDatabase.CreateAsync(isGuarded);
        var probe = new Probe { Source = database.Context.Accounts };
        var field = SearchField.Define<Account, int>(
            "Peers",
            account => probe.Counted.Count(peer => peer.Id == account.Id));

        var page = await Repository(database).PageAsync(Search.All<Account>().Sorted.By[field].Asc.Page(1).OfSize(10));

        Assert.Equal([OwnAccountId], page.Results.Select(account => account.Id));
        Assert.Equal(1, probe.Invocations);
    }

    [Theory]
    [MemberData(nameof(OperationsInBothModes))]
    public async Task A_getter_that_throws_is_reported_with_its_rule_and_member(string operation, bool isGuarded)
    {
        await using var database = await TenantDatabase.CreateAsync(isGuarded);
        var broken = new Broken();
        var rule = Spec.Define<Account>(
            "account.broken",
            "Broken",
            account => broken.Query.Any(peer => peer.Id == account.Id));

        var exception = await Assert.ThrowsAsync<SpecificationTranslationException>(() =>
            Operations[operation](Repository(database), rule));

        var error = Assert.Single(exception.Errors);
        Assert.Equal(EntityFrameworkTranslationErrorCodes.RuleTranslationFailed, error.Code);
        Assert.Equal("account.broken", error.RuleId);
        Assert.Contains("'Broken'", error.Message);
        Assert.Contains("'Broken.Query'", error.Message);
        Assert.Equal(1, broken.Reads);
        Assert.Empty(database.Commands.Executed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_getter_that_throws_does_not_matter_where_EF_Core_skips_it(bool isGuarded)
    {
        await using var database = await TenantDatabase.CreateAsync(isGuarded);
        var broken = new Broken();
        var isUsed = false;
        var rule = Spec.Define<Account>(
            "account.skipped",
            "Skipped",
            account => !isUsed || broken.Query.Any(peer => peer.Id == account.Id));

        Assert.Single(await Repository(database).ListAsync(rule));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_captured_id_list_produces_the_same_sql_as_plain_EF_Core(bool isGuarded)
    {
        await using var database = await TenantDatabase.CreateAsync(isGuarded);
        var context = database.Context;
        var ids = new List<int> { OwnAccountId, OtherAccountId };
        var name = OwnAccountName;
        Expression<Func<Account, bool>> predicate = account => ids.Contains(account.Id) && account.Name == name;
        _ = await context.Accounts.AsNoTracking().Where(predicate).ToListAsync();
        var plain = Assert.Single(database.Commands.Executed);
        database.Commands.Reset();

        await Repository(database).ListAsync(Spec.Define("account.known", "Known", predicate));

        Assert.Contains("@ids", plain);
        Assert.Contains("@name", plain);
        Assert.Equal([plain], database.Commands.Executed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Sequences_that_could_be_queries_produce_the_same_sql_as_plain_EF_Core(bool isGuarded)
    {
        await using var database = await TenantDatabase.CreateAsync(isGuarded);
        var context = database.Context;
        IEnumerable<int> ids = new List<int> { OwnAccountId, OtherAccountId };
        var holder = new { Limits = (IReadOnlyList<int?>)[10, null] };
        var queries = new List<IQueryable<Account>> { context.Accounts.Where(peer => ids.Contains(peer.Id)) };
        Expression<Func<Account, bool>> predicate =
            account => ids.Contains(account.Id) &&
                ids.Contains(account.TenantId) &&
                holder.Limits.Contains(account.CreditLimit) &&
                queries[0].Any(peer => peer.Id == account.Id);
        _ = await context.Accounts.AsNoTracking().Where(predicate).ToListAsync();
        var plain = Assert.Single(database.Commands.Executed);
        database.Commands.Reset();

        await Repository(database).ListAsync(Spec.Define("account.known", "Known", predicate));

        Assert.Equal([plain], database.Commands.Executed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_boxed_database_clock_still_runs_in_the_database(bool isGuarded)
    {
        await using var database = await TenantDatabase.CreateAsync(isGuarded);
        Expression<Func<Account, bool>> predicate = account => !Equals(account.OpenedAt, DateTime.UtcNow);
        _ = await database.Context.Accounts.AsNoTracking().Where(predicate).ToListAsync();
        var plain = Assert.Single(database.Commands.Executed);
        database.Commands.Reset();

        await Repository(database).ListAsync(Spec.Define("account.past", "Past", predicate));

        Assert.Contains("'now'", plain);
        Assert.Equal([plain], database.Commands.Executed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Different_captured_values_share_one_compiled_query(bool isGuarded)
    {
        const int executions = 1_000;
        var compilations = new CompilationCounter();
        await using var connection = new SqliteConnection("Filename=:memory:");
        await connection.OpenAsync();
        await using var database = Over(
            null,
            options => options.UseSqlite(connection).AddInterceptors(compilations),
            isGuarded);
        await database.SeedAsync();
        var repository = Repository(database);
        await RunAsync(0);
        var afterTheFirst = compilations.Count;

        for (var id = 1; id < executions; id++)
        {
            await RunAsync(id);
        }

        Assert.True(afterTheFirst > 0);
        Assert.Equal(afterTheFirst, compilations.Count);

        Task<IReadOnlyList<Account>> RunAsync(int id)
        {
            var ids = new List<int> { id };
            IEnumerable<int> sequence = [id];
            var peers = database.Context.Accounts.Where(peer => peer.Id != id);
            var queries = new[] { peers };
            return repository.ListAsync(Spec.Define<Account>(
                "account.varied",
                "Varied",
                account => peers.Any(peer => ids.Contains(peer.Id)) ||
                    queries[0].Any(peer => peer.Id == id) ||
                    sequence.Contains(account.Id)));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_query_from_another_context_is_a_structured_error(bool isGuarded)
    {
        await using var database = await TenantDatabase.CreateAsync(isGuarded);
        await using var other = await TenantDatabase.CreateAsync(isGuarded);
        IQueryable<Account> foreign = other.Context.Accounts;
        var rule = Spec.Define<Account>(
            "account.foreign",
            "Foreign",
            account => foreign.Any(peer => peer.Id == account.Id));

        var exception = await Assert.ThrowsAsync<SpecificationTranslationException>(() =>
            Repository(database).ListAsync(rule));

        var error = Assert.Single(exception.Errors);
        Assert.Equal(EntityFrameworkTranslationErrorCodes.RuleTranslationFailed, error.Code);
        Assert.Equal("account.foreign", error.RuleId);
        Assert.Empty(database.Commands.Executed);
        Assert.Empty(other.Commands.Executed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Pinning_keeps_the_declared_type_of_a_query(bool isGuarded)
    {
        await using var database = await TenantDatabase.CreateAsync(isGuarded);
        var context = database.Context;
        IQueryable<Invoice> invoices = context.Invoices;
        var set = context.Accounts;
        var ordered = context.Accounts
            .Where(account => invoices.Any(invoice => invoice.AccountId == account.Id))
            .OrderBy(account => account.Id);
        var rule = Spec.Define<Account>(
            "account.typed",
            "Typed",
            account => set.AsQueryable().Any(peer => peer.Id == account.Id) &&
                ordered.ThenBy(peer => peer.Name).Any(peer => peer.Id == account.Id));

        Assert.Single(await Repository(database).ListAsync(rule));
    }

    [Fact]
    public async Task A_query_with_an_include_is_pinned()
    {
        await using var database = await TenantDatabase.CreateAsync();
        var context = database.Context;
        IQueryable<Invoice> invoices = context.Invoices;
        var included = context.Accounts
            .Where(account => invoices.Any(invoice => invoice.AccountId == account.Id))
            .Include(account => account.Invoices);
        var rule = Spec.Define<Account>(
            "account.included",
            "Included",
            account => included.Any(peer => peer.Id == account.Id));

        Assert.Single(await Repository(database).ListAsync(rule));
    }

    private static EntityFrameworkRepository<Account> Repository(TenantDatabase database) =>
        new(database.Context, MissingQueryFilterGuard.InspectRulesOnly);

    private sealed class Broken
    {
        public int Reads { get; private set; }

        public IQueryable<Account> Query
        {
            get
            {
                Reads++;
                throw new InvalidOperationException("No query.");
            }
        }
    }

    private sealed class CompilationCounter : IQueryExpressionInterceptor
    {
        public int Count { get; private set; }

        public Expression QueryCompilationStarting(Expression queryExpression, QueryExpressionEventData eventData)
        {
            Count++;
            return queryExpression;
        }
    }
}
