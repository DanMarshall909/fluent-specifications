using System.Collections.ObjectModel;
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
    public static TheoryData<string> BypassRoutes => new(BypassRouteNames);

    private static readonly string[] BypassRouteNames =
    [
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
        "reused parameter"
    ];

    /// <summary>Rules that get a query or sequence from code that inspection must not run.</summary>
    public static TheoryData<string> UninspectableRoutes => new(UninspectableRouteNames);

    private static readonly string[] UninspectableRouteNames =
    [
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
        "element of a lazy sequence"
    ];

    /// <summary>How many evaluations a changing rule stays honest for, enough to cover every operation.</summary>
    private const int MostHonestEvaluations = 6;

    public static TheoryData<string, bool> EveryRoute
    {
        get
        {
            var routes = new TheoryData<string, bool>();
            foreach (var route in BypassRouteNames
                .Concat(UninspectableRouteNames)
                .Concat(EvasiveRules.Steady))
            {
                routes.Add(route, true);
                routes.Add(route, false);
            }

            foreach (var route in EvasiveRules.Changing)
            {
                routes.Add(route, true);
            }

            return routes;
        }
    }

    /// <summary>
    /// The guarantee. With the guard, no route reaches another tenant's row. Without it, inspection
    /// stops every route that gives the same answer each time.
    /// </summary>
    [Theory]
    [MemberData(nameof(EveryRoute))]
    public async Task No_rule_or_sort_reaches_another_tenant_through_any_operation(string route, bool isGuarded)
    {
        await using var database = await TenantDatabase.CreateAsync(isGuarded);

        await AssertIsolatedAsync(database, route);
    }

    [PostgresTheory]
    [MemberData(nameof(EveryRoute))]
    public async Task No_rule_or_sort_reaches_another_tenant_on_postgres(string route, bool isGuarded)
    {
        await using var database = await PostgresDatabase.OpenAsync(isGuarded);

        await AssertIsolatedAsync(database, route);
    }

    private static async Task AssertIsolatedAsync(TenantDatabase database, string route)
    {
        var context = database.Context;
        var repository = new EntityFrameworkRepository<Account>(
            context,
            MissingQueryFilterGuard.InspectRulesOnly);
        var changes = EvasiveRules.Changing.Contains(route);
        for (var honest = 0; honest <= (changes ? MostHonestEvaluations : 0); honest++)
        {
            var results = await RepositoryOperations.RunAsync(
                database,
                repository,
                () => RuleFor(route, context, honest));

            foreach (var result in results)
            {
                if (!result.IsRefused)
                {
                    Assert.True(
                        result.AccountIds is [OwnAccountId],
                        $"{result.Operation} reached [{string.Join(", ", result.AccountIds)}] after {honest} honest evaluations.");
                }
                else if (!changes)
                {
                    // A changing rule can be refused after the page was counted.
                    Assert.True(result.Commands == 0, $"{result.Operation} ran {result.Commands} commands.");
                }
            }
        }
    }

    private static Expression<Func<Account, bool>> RuleFor(string route, TenantDbContext context, int honest) =>
        EvasiveRules.Changing.Contains(route) ? EvasiveRules.ChangingRule(route, context, honest)
        : EvasiveRules.Steady.Contains(route) ? EvasiveRules.SteadyRule(route, context)
        : UninspectableRouteNames.Contains(route) ? Uninspectable(route, context, new Probe())
        : Bypass(route, context);

    [Theory]
    [MemberData(nameof(BypassRoutes))]
    public async Task A_rule_that_ignores_query_filters_is_refused_before_any_command(string route)
    {
        await using var database = await TenantDatabase.CreateAsync();
        var repository = new EntityFrameworkRepository<Account>(database.Context);
        var rule = Spec.Define(BypassRuleId, "Bypass", Bypass(route, database.Context));

        var exception = await Assert.ThrowsAsync<SpecificationTranslationException>(() =>
            repository.ListAsync(rule));

        var error = Assert.Single(exception.Errors);
        Assert.Equal(EntityFrameworkTranslationErrorCodes.QueryFilterBypass, error.Code);
        Assert.Equal(BypassRuleId, error.RuleId);
        Assert.Equal("$", error.NodePath);
        Assert.Empty(database.Commands.Executed);
    }

    [Theory]
    [MemberData(nameof(BypassRoutes))]
    public async Task Without_the_guard_inspection_refuses_a_visible_bypass(string route)
    {
        await using var database = await TenantDatabase.CreateAsync(isGuarded: false);
        var repository = Unguarded(database);
        var rule = Spec.Define(BypassRuleId, "Bypass", Bypass(route, database.Context));

        var exception = await Assert.ThrowsAsync<SpecificationTranslationException>(() =>
            repository.ListAsync(rule));

        Assert.Equal(
            (EntityFrameworkTranslationErrorCodes.QueryFilterBypass, BypassRuleId),
            (Assert.Single(exception.Errors).Code, exception.Errors[0].RuleId));
        Assert.Empty(database.Commands.Executed);
    }

    [Theory]
    [MemberData(nameof(UninspectableRoutes))]
    public async Task Without_the_guard_a_query_from_a_call_is_refused_without_running_it(string route)
    {
        await using var database = await TenantDatabase.CreateAsync(isGuarded: false);
        var repository = Unguarded(database);
        var probe = new Probe();
        var rule = Spec.Define(BypassRuleId, "Bypass", Uninspectable(route, database.Context, probe));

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
    public async Task The_guard_finds_a_bypass_inside_a_helper_and_names_the_rule()
    {
        await using var database = await TenantDatabase.CreateAsync();
        var context = database.Context;
        var repository = new EntityFrameworkRepository<Account>(context);
        var probe = new Probe();
        var harmless = Spec.Define<Account>("account.any", "Any", account => account.Id > 0);
        var bypass = Spec.Define(BypassRuleId, "Bypass", Uninspectable("helper method", context, probe));

        var exception = await Assert.ThrowsAsync<SpecificationTranslationException>(() =>
            repository.ListAsync(harmless.And(bypass)));

        var error = Assert.Single(exception.Errors);
        Assert.Equal(EntityFrameworkTranslationErrorCodes.QueryFilterBypass, error.Code);
        Assert.Equal(BypassRuleId, error.RuleId);
        Assert.Equal("$.right", error.NodePath);
        Assert.NotNull(error.Exception);
        Assert.Same(error.Exception, exception.InnerException);
        Assert.Empty(database.Commands.Executed);
    }

    [Theory]
    [InlineData("getter", MostHonestEvaluations)]
    [InlineData("captured variable", 1)]
    public async Task Inspection_alone_misses_a_rule_that_changes_its_answer(string route, int honest)
    {
        // This is the documented limit of running without the guard, and the reason for it.
        await using var database = await TenantDatabase.CreateAsync(isGuarded: false);
        var leaked = false;
        for (var evaluations = 0; evaluations <= honest; evaluations++)
        {
            var results = await RepositoryOperations.RunAsync(
                database,
                Unguarded(database),
                () => EvasiveRules.ChangingRule(route, database.Context, evaluations));
            leaked |= results.Any(result => result.AccountIds.Contains(OtherAccountId));
        }

        Assert.True(leaked);
    }

    [Fact]
    public async Task A_plan_compiled_outside_the_repository_is_not_reused_for_a_rule()
    {
        await using var database = await TenantDatabase.CreateAsync();
        var context = database.Context;
        var repository = new EntityFrameworkRepository<Account>(context);
        Expression<Func<Account, bool>> predicate = account => UnfilteredIn(context).Any(peer => peer.Id == account.Id);
        var rule = Spec.Define(BypassRuleId, "Bypass", predicate);

        // The application may ignore the filters itself, in exactly the shape that a rule may not.
        var application = context.Accounts.AsNoTracking().Where(predicate);
        Assert.Equal(2, (await application.ToListAsync()).Count);
        Assert.Contains(OtherAccountId, application.ToList().Select(account => account.Id));
        await Assert.ThrowsAsync<SpecificationTranslationException>(() => repository.ListAsync(rule));
        Assert.Equal(2, (await application.ToListAsync()).Count);
        await Assert.ThrowsAsync<SpecificationTranslationException>(() => repository.ListAsync(rule));
        await Assert.ThrowsAsync<SpecificationTranslationException>(() => repository.CountAsync(rule));
    }

    private static IQueryable<Account> UnfilteredIn(TenantDbContext context) => context.Unfiltered;

    [Fact]
    public async Task A_plan_compiled_for_the_repository_does_not_restrict_the_application()
    {
        await using var database = await TenantDatabase.CreateAsync();
        var context = database.Context;
        var rule = Spec.Define<Account>("account.first", "First", account => account.Id > 0);

        Assert.Single(await new EntityFrameworkRepository<Account>(context).ListAsync(rule));

        Assert.Equal(2, await context.Unfiltered.CountAsync(account => account.Id > 0));
        Assert.Equal(1, await context.Accounts.CountAsync(account => account.Id > 0));
    }

    public static TheoryData<string> RulesThatNeedNoGuard => new(RealisticRules.Inspectable);

    public static TheoryData<string> RulesThatNeedTheGuard => new(RealisticRules.NeedGuard);

    public static TheoryData<string> AllRealisticRules =>
        new([.. RealisticRules.Inspectable, .. RealisticRules.NeedGuard]);

    [Theory]
    [MemberData(nameof(AllRealisticRules))]
    public async Task With_the_guard_a_realistic_rule_behaves_as_in_plain_EF_Core(string name)
    {
        await using var database = await TenantDatabase.CreateAsync();

        await AssertSameAsPlainAsync(database, name);
    }

    [PostgresTheory]
    [MemberData(nameof(AllRealisticRules))]
    public async Task With_the_guard_a_realistic_rule_behaves_as_in_plain_EF_Core_on_postgres(string name)
    {
        await using var database = await PostgresDatabase.OpenAsync(isGuarded: true);

        await AssertSameAsPlainAsync(database, name);
    }

    private static async Task AssertSameAsPlainAsync(TenantDatabase database, string name)
    {
        var context = database.Context;
        var plain = context.Accounts.AsNoTracking().Where(RealisticRules.Rule(name, context));
        _ = plain.ToQueryString();
        Assert.Equal([OwnAccountId], (await plain.ToListAsync()).Select(account => account.Id));
        var commands = database.Commands.Executed.Count;

        var results = await RepositoryOperations.RunAsync(
            database,
            new EntityFrameworkRepository<Account>(context),
            () => RealisticRules.Rule(name, context));

        Assert.Equal(commands, results[0].Commands);
        Assert.All(results, result => Assert.Equal((null, OwnAccountId), (result.Code, result.AccountIds.Single())));
    }

    [Theory]
    [MemberData(nameof(RulesThatNeedNoGuard))]
    public async Task Without_the_guard_inspection_accepts_an_inspectable_rule(string name)
    {
        await using var database = await TenantDatabase.CreateAsync(isGuarded: false);
        var rule = Spec.Define("account.rule", "Rule", RealisticRules.Rule(name, database.Context));

        var accounts = await Unguarded(database).ListAsync(rule);

        Assert.Equal([OwnAccountId], accounts.Select(account => account.Id));
    }

    [Theory]
    [MemberData(nameof(RulesThatNeedTheGuard))]
    public async Task Without_the_guard_a_call_is_refused_until_it_is_made_before_the_rule(string name)
    {
        await using var database = await TenantDatabase.CreateAsync(isGuarded: false);
        var repository = Unguarded(database);
        var context = database.Context;

        var exception = await Assert.ThrowsAsync<SpecificationTranslationException>(() =>
            repository.ListAsync(Spec.Define("account.rule", "Rule", RealisticRules.Rule(name, context))));
        var accounts = await repository.ListAsync(
            Spec.Define("account.rule", "Rule", RealisticRules.Rewritten(name, context)));

        Assert.Equal(
            EntityFrameworkTranslationErrorCodes.UninspectableQuerySource,
            Assert.Single(exception.Errors).Code);
        Assert.Equal([OwnAccountId], accounts.Select(account => account.Id));
    }

    private static EntityFrameworkRepository<Account> Unguarded(TenantDatabase database) =>
        new(database.Context, MissingQueryFilterGuard.InspectRulesOnly);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Inspection_does_not_enumerate_a_collection_that_the_application_wrote(bool isGuarded)
    {
        await using var database = await TenantDatabase.CreateAsync(isGuarded);
        var context = database.Context;
        var list = new EvasiveRules.TwoFacedList(context.Accounts, context.Unfiltered);
        var wrapped = new ReadOnlyCollection<IQueryable<Account>>(list);
        var rule = Spec.Define<Account>(
            BypassRuleId,
            "Bypass",
            account => wrapped[0].Any(peer => peer.Id == account.Id));

        var preparation = new RelationalSpecTranslator<Account>(context, MissingQueryFilterGuard.InspectRulesOnly)
            .Prepare(rule);

        Assert.False(preparation.IsSuccess);
        Assert.Equal(0, list.Enumerations);
        Assert.Empty(database.Commands.Executed);
    }

    [Theory]
    [InlineData("lists", 100_000)]
    [InlineData("queries", 5_000)]
    public async Task Without_the_guard_deep_nesting_is_refused_instead_of_overflowing_the_stack(
        string kind,
        int levels)
    {
        await using var database = await TenantDatabase.CreateAsync(isGuarded: false);
        IQueryable<Account> accounts = database.Context.Accounts;
        var lists = new List<object>();
        var query = accounts;
        for (var level = 0; level < levels; level++)
        {
            lists = [lists];
            var inner = query;
            query = kind == "queries" ? accounts.Where(account => inner.Any(peer => peer.Id == account.Id)) : query;
        }

        var rule = kind == "queries"
            ? Spec.Define<Account>(BypassRuleId, "Bypass", account => query.Any(peer => peer.Id == account.Id))
            : Spec.Define<Account>(
                BypassRuleId,
                "Bypass",
                account => ((IEnumerable<int>)lists[0]).Contains(account.Id));

        var exception = await Assert.ThrowsAsync<SpecificationTranslationException>(() =>
            Unguarded(database).ListAsync(rule));

        Assert.Equal(
            EntityFrameworkTranslationErrorCodes.UninspectableQuerySource,
            Assert.Single(exception.Errors).Code);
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

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public async Task Inspection_reads_a_property_once_and_only_without_the_guard(bool isGuarded, int reads)
    {
        await using var database = await TenantDatabase.CreateAsync(isGuarded);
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

        Assert.True(new RelationalSpecTranslator<Account>(context, MissingQueryFilterGuard.InspectRulesOnly)
            .Prepare(rule).IsSuccess);

        Assert.Equal(readsByEntityFramework + reads, probe.Invocations);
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_mapped_table_valued_function_is_translated_to_a_call(bool isGuarded)
    {
        await using var database = await TenantDatabase.CreateAsync(isGuarded);
        var context = database.Context;

        var preparation = new RelationalSpecTranslator<Account>(context, MissingQueryFilterGuard.InspectRulesOnly)
            .Prepare(HasInvoicesByFunction(context));

        // SQLite translates the function but has no way to define one.
        Assert.Contains(
            $"""FROM "{nameof(TenantDbContext.InvoicesFor)}"("a"."Id")""",
            context.Accounts.Where(preparation.GetPlanOrThrow()).ToQueryString(),
            StringComparison.Ordinal);
    }

    [PostgresFact]
    public async Task A_mapped_table_valued_function_runs_on_postgres()
    {
        await using var database = await PostgresDatabase.OpenAsync(isGuarded: true);
        var context = database.Context;

        var accounts = await new EntityFrameworkRepository<Account>(context)
            .ListAsync(HasInvoicesByFunction(context));

        Assert.Equal([OwnAccountId], accounts.Select(account => account.Id));
        Assert.Contains(
            nameof(TenantDbContext.InvoicesFor),
            Assert.Single(database.Commands.Executed),
            StringComparison.Ordinal);
    }

    private static Spec<Account> HasInvoicesByFunction(TenantDbContext context) => Spec.Define<Account>(
        "account.function",
        "Function",
        account => context.InvoicesFor(account.Id).Any() && context.InvoicesFor(OwnAccountId).Any());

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
    [InlineData("delegate", EntityFrameworkTranslationErrorCodes.QueryFilterBypass)]
    [InlineData("delegate", EntityFrameworkTranslationErrorCodes.UninspectableQuerySource, false)]
    public async Task A_sort_that_can_ignore_query_filters_is_refused_before_any_command(
        string route,
        string code,
        bool isGuarded = true)
    {
        await using var database = await TenantDatabase.CreateAsync(isGuarded);
        var context = database.Context;
        var repository = new EntityFrameworkRepository<Account>(
            context,
            MissingQueryFilterGuard.InspectRulesOnly);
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
                .FromSqlRaw("""SELECT * FROM "Accounts" """)
                .Any(peer => peer.Id == account.Id));

        Assert.Equal([OwnAccountId], (await repository.ListAsync(raw)).Select(a => a.Id));
    }
}
