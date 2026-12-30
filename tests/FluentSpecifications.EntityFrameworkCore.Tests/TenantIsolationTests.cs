using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Xunit;
using static FluentSpecifications.EntityFrameworkCore.Tests.TenantDatabase;
using static FluentSpecifications.EntityFrameworkCore.Tests.TenantRules;

namespace FluentSpecifications.EntityFrameworkCore.Tests;

public sealed class TenantIsolationTests
{
    private const string BypassRuleId = "account.bypass";

    /// <summary>Rules in which the call is visible without running any of the rule's code.</summary>
    public static TheoryData<string> BypassRoutes => new(
        "captured query",
        "named filter overload",
        "inline call",
        "context property",
        "query typed as IEnumerable",
        "materialized inside the rule",
        "nested lambda",
        "composed captured query",
        "captured expression",
        "captured array element",
        "captured array",
        "inline array",
        "array First",
        "captured list element",
        "captured dictionary element",
        "captured lazy",
        "captured tuple",
        "captured record",
        "deep closure",
        "static field",
        "static property",
        "context Set",
        "base class hides the query",
        "list class hides the query",
        "generic constraint",
        "object cast",
        "Cast operator",
        "AsEnumerable",
        "conditional",
        "coalesce",
        "Concat",
        "join",
        "EF.Property",
        "EF.Parameter",
        "EF.Constant",
        "raw SQL",
        "scalar cast to object",
        "scalar in object.Equals",
        "inline query passed to a helper",
        "captured query passed to a helper",
        "list cast to IReadOnlyList",
        "constant",
        "constant typed as IEnumerable",
        "inlined query expression",
        "invoked lambda",
        "block",
        "reducible extension",
        "reused parameter");

    /// <summary>Rules that get a query or sequence from code that inspection must not run.</summary>
    public static TheoryData<string> UninspectableRoutes => new(
        "helper method",
        "helper method declared as a sequence",
        "helper method declared as a list",
        "helper method declared as object",
        "helper method inside a captured query",
        "helper method inside a wholly captured condition",
        "query extension method",
        "delegate",
        "delegate with an argument",
        "delegate with a rule argument",
        "delegate returning a sequence",
        "delegate passed to an operator",
        "delegate invoked per element",
        "member of a helper result",
        "member of a captured element",
        "element of a lazy sequence");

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
        Assert.Empty(database.Commands.Executed);
    }

    [Theory]
    [MemberData(nameof(UninspectableRoutes))]
    public async Task A_rule_that_gets_a_query_from_a_call_is_refused_without_running_it(string route)
    {
        await using var database = await TenantDatabase.CreateAsync();
        var repository = new EntityFrameworkRepository<Account>(database.Context);
        var probe = new Probe();
        var rule = Spec.Define(BypassRuleId, "Bypass", Uninspectable(route, database.Context, probe));
        database.Commands.Reset();

        var exception = await Assert.ThrowsAsync<SpecificationTranslationException>(() =>
            repository.ListAsync(rule));

        var error = Assert.Single(exception.Errors);
        Assert.Equal(EntityFrameworkTranslationErrorCodes.UninspectableQuerySource, error.Code);
        Assert.Equal(BypassRuleId, error.RuleId);
        Assert.Equal("$", error.NodePath);
        Assert.Equal(0, probe.Invocations);
        Assert.Empty(database.Commands.Executed);
    }

    [Fact]
    public async Task A_helper_that_changes_its_answer_after_inspection_cannot_leak()
    {
        await using var database = await TenantDatabase.CreateAsync();
        var context = database.Context;
        var repository = new EntityFrameworkRepository<Account>(context);
        var probe = new Probe();
        var rule = Spec.Define<Account>(
            BypassRuleId,
            "Bypass",
            account => probe.ChangesItsAnswer(context).Any(peer => peer.Id == account.Id));

        for (var attempt = 0; attempt < 4; attempt++)
        {
            await Assert.ThrowsAsync<SpecificationTranslationException>(() => repository.ListAsync(rule));
        }

        Assert.Equal(0, probe.Invocations);
    }

    [Fact]
    public async Task Inspection_adds_no_command_and_no_helper_call_to_a_legitimate_rule()
    {
        await using var database = await TenantDatabase.CreateAsync();
        var context = database.Context;
        var repository = new EntityFrameworkRepository<Account>(context);
        var probe = new Probe();
        Expression<Func<Account, bool>> predicate = account =>
            probe.Same(probe.Same(probe.IdsOf(context.Accounts))).Contains(account.Id);

        database.Commands.Reset();
        var query = context.Accounts.AsNoTracking().Where(predicate);
        _ = query.ToQueryString();
        _ = await query.ToListAsync();
        var withoutTheLibrary = (Commands: database.Commands.Executed.Count, Calls: probe.Reset());

        database.Commands.Reset();
        var accounts = await repository.ListAsync(Spec.Define("account.known", "Known", predicate));

        Assert.Equal([OwnAccountId], accounts.Select(account => account.Id));
        Assert.True(withoutTheLibrary.Calls > 0);
        Assert.Equal(
            withoutTheLibrary,
            (database.Commands.Executed.Count, probe.Invocations));
    }

    [Fact]
    public async Task Inspection_reads_a_property_once_however_often_the_rule_uses_it()
    {
        await using var database = await TenantDatabase.CreateAsync();
        var context = database.Context;
        var probe = new Probe { Source = context.Accounts };
        var rule = Spec.Define<Account>(
            "account.twice",
            "Twice",
            account => probe.Counted.Any(peer => peer.Id == account.Id) &&
                probe.Counted.Any(peer => peer.TenantId == account.TenantId));
        var query = context.Accounts.Where(account =>
            probe.Counted.Any(peer => peer.Id == account.Id) &&
            probe.Counted.Any(peer => peer.TenantId == account.TenantId));
        _ = query.ToQueryString();
        var readsByEntityFramework = probe.Reset();

        Assert.True(new RelationalSpecTranslator<Account>(context).Prepare(rule).IsSuccess);

        Assert.Equal(readsByEntityFramework + 1, probe.Invocations);
    }

    [Fact]
    public async Task Inspection_does_not_read_a_property_that_cannot_hold_a_query()
    {
        await using var database = await TenantDatabase.CreateAsync();
        var probe = new Probe { Limit = 10 };
        Expression<Func<Account, bool>> predicate = account => account.Id < probe.CountedLimit;
        _ = database.Context.Accounts.AsNoTracking().Where(predicate).ToQueryString();
        var readsByEntityFramework = probe.Reset();

        var rule = Spec.Define("account.limited", "Limited", predicate);
        Assert.True(new RelationalSpecTranslator<Account>(database.Context).Prepare(rule).IsSuccess);

        Assert.Equal(readsByEntityFramework, probe.Invocations);
    }

    [Fact]
    public async Task Paging_prepares_the_filter_once()
    {
        await using var database = await TenantDatabase.CreateAsync();
        var context = database.Context;
        var repository = new EntityFrameworkRepository<Account>(context);
        var probe = new Probe();
        var rule = Spec.Define<Account>(
            "account.known",
            "Known",
            account => probe.Same(new[] { OwnAccountId }).Contains(account.Id));

        Assert.True(new RelationalSpecTranslator<Account>(context).Prepare(rule).IsSuccess);
        var callsToPrepareTheFilter = probe.Reset();
        var page = await repository.PageAsync(Search.Matching(rule)
            .Sorted.By[SearchField.Define<Account, int>("Id", account => account.Id)].Asc
            .Page(1).OfSize(10));

        // The filter, the shaped page, the count, and the rows.
        Assert.Equal(1, page.TotalResults);
        Assert.Equal(callsToPrepareTheFilter * 4, probe.Invocations);
    }

    public static TheoryData<string> CapturedData => new(
        "array",
        "list",
        "set",
        "immutable array",
        "sequence",
        "read-only list",
        "null list",
        "guarded null holder",
        "strings",
        "projected objects",
        "lazily filtered objects",
        "computed inline",
        "scalar member of a helper result",
        "value object from a helper",
        "array from a helper",
        "materialized inline",
        "in-memory query",
        "projected subquery",
        "interpolated SQL");

    [Theory]
    [MemberData(nameof(CapturedData))]
    public async Task Ordinary_captured_data_is_accepted(string source)
    {
        await using var database = await TenantDatabase.CreateAsync();
        var repository = new EntityFrameworkRepository<Account>(database.Context);
        var rule = Spec.Define("account.known", "Known", Legitimate(source, database.Context));

        var accounts = await repository.ListAsync(rule);

        Assert.Equal([OwnAccountId], accounts.Select(account => account.Id));
    }

    [Fact]
    public async Task A_mapped_table_valued_function_is_accepted()
    {
        await using var database = await TenantDatabase.CreateAsync();
        var context = database.Context;
        var rule = Spec.Define<Account>(
            "account.function",
            "Function",
            account => context.InvoicesFor(account.Id).Any() && context.InvoicesFor(1).Any());

        var preparation = new RelationalSpecTranslator<Account>(context).Prepare(rule);

        // SQLite cannot run table-valued functions, so this proves inspection and nothing more.
        Assert.DoesNotContain(
            preparation.Errors,
            error => error.Code is EntityFrameworkTranslationErrorCodes.UninspectableQuerySource
                or EntityFrameworkTranslationErrorCodes.QueryFilterBypass);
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
        Assert.Empty(database.Commands.Executed);
    }

    [Theory]
    [InlineData("captured query", EntityFrameworkTranslationErrorCodes.QueryFilterBypass)]
    [InlineData("hidden query", EntityFrameworkTranslationErrorCodes.QueryFilterBypass)]
    [InlineData("lazy", EntityFrameworkTranslationErrorCodes.QueryFilterBypass)]
    [InlineData("delegate", EntityFrameworkTranslationErrorCodes.UninspectableQuerySource)]
    public async Task A_sort_that_can_ignore_query_filters_is_refused_before_any_command(
        string route,
        string code)
    {
        await using var database = await TenantDatabase.CreateAsync();
        var context = database.Context;
        var repository = new EntityFrameworkRepository<Account>(context);
        var smuggled = context.Accounts.IgnoreQueryFilters();
        AccountSequence hidden = new HiddenQuery(smuggled);
        var lazy = new Lazy<IQueryable<Account>>(() => smuggled);
        Func<IQueryable<Account>> factory = () => smuggled;
        Expression<Func<Account, int>> selector = route switch
        {
            "captured query" => account => smuggled.Count(peer => peer.Id == account.Id),
            "hidden query" => account => hidden.Count(peer => peer.Id == account.Id),
            "lazy" => account => lazy.Value.Count(peer => peer.Id == account.Id),
            _ => account => factory().Count(peer => peer.Id == account.Id)
        };
        var search = Search.All<Account>()
            .Sorted.By[SearchField.Define<Account, int>("Id", account => account.Id)].Asc
            .Then.By[SearchField.Define("Peers", selector)].Asc
            .Page(1).OfSize(10);
        database.Commands.Reset();

        var exception = await Assert.ThrowsAsync<SpecificationTranslationException>(() =>
            repository.PageAsync(search));

        var error = Assert.Single(exception.Errors);
        Assert.Equal(code, error.Code);
        Assert.Equal("$.sort[1]", error.NodePath);
        Assert.Null(error.RuleId);
        Assert.Empty(database.Commands.Executed);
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
}
