---
title: Entity Framework Core
description: Keep IQueryable inside infrastructure, preflight relational translation, and account explicitly for nulls, collations, navigations, filters, and provider limits.
order: 6
section: Infrastructure
---

EF Core is one implementation of the provider-neutral repository boundary.
Applications pass Boolean rules or immutable searches to repositories; they do
not receive deferred queries, provider expressions, or EF configuration.

## Use the EF implementation

The [repository extension guide](/docs/repositories/) defines the
provider-neutral `IReadRepository<T>` contract and its materialization
semantics. Add the EF
infrastructure package when using EF Core 10 or 11; it brings the starter, repository,
and expression packages transitively:

```shell
dotnet add package DanMarshall.FluentSpecifications.EntityFrameworkCore --version 3.1.0
```

### Register the query filter guard

If any entity in the model has a global query filter, such as a tenant or soft-delete
filter, add `UseSpecificationQueryFilterGuard()` where the context is configured:

```csharp symbol="M:FluentSpecifications.EntityFrameworkCore.Tests.TenantRegistration.AddTenantData(Microsoft.Extensions.DependencyInjection.IServiceCollection,System.String)"
public static IServiceCollection AddTenantData(
    this IServiceCollection services,
    string connectionString) =>
    services
        .AddDbContext<TenantDbContext>(options => options
            .UseSqlite(connectionString)
            .UseSpecificationQueryFilterGuard())
        .AddScoped<DbContext>(provider => provider.GetRequiredService<TenantDbContext>())
        .AddScoped(typeof(IReadRepository<>), typeof(EntityFrameworkRepository<>));
```

Without that line the repository refuses every rule with
`ef-core-query-filter-guard-missing`. A model without query filters does not need it.
The guard works with pooled contexts and context factories, and registering it twice is
harmless. [Global filters still apply](#global-filters-still-apply) explains what it
guarantees.

### Query through the repository

EF Core then supplies one implementation for mapped reference types:

```csharp symbol="M:FluentSpecifications.EntityFrameworkCore.Tests.OrderFulfilmentExamples.Repository_example_executes_the_same_rule_in_sqlite"
[Fact]
public async Task Repository_example_executes_the_same_rule_in_sqlite()
{
    await using var database = await ExampleDatabase.CreateAsync();
    IReadRepository<Order> repository =
        new EntityFrameworkRepository<Order>(database.Context);
    var ready = CanShip.And(HighPriority.Or.ManualOverride).And.Not.Suspended;

    var orders = await repository.ListAsync(ready);

    Assert.Equal([1, 2], orders.Select(order => order.Id).Order().ToArray());
}
```

Application code can depend on the interface while infrastructure constructs
`EntityFrameworkRepository<T>` with its `DbContext`. The provider constraint
stays on the implementation; it does not spread into the generic contract.

Projection, includes, tracking, split queries, provider functions, and cache
policy remain infrastructure concerns.

## Translation is checked before execution

The EF implementation composes the complete expression and asks the configured
provider to translate it before executing a command. An unsupported filter
produces structured rule and tree-path errors; it does not fetch an unbounded
set and retry in memory:

```csharp symbol="M:FluentSpecifications.EntityFrameworkCore.Tests.OrderFulfilmentExamples.Unsupported_filter_fails_before_any_select_is_executed"
[Fact]
public async Task Unsupported_filter_fails_before_any_select_is_executed()
{
    await using var database = await ExampleDatabase.CreateAsync();
    database.CommandCounter.Reset();
    var repository = new EntityFrameworkRepository<Order>(database.Context);
    var inMemoryCandidate = new Order { CustomerName = "ALICE" };
    var rule = CustomerNamedIgnoringCase("alice");

    Assert.True(rule.Matches(inMemoryCandidate));

    var exception = await Assert.ThrowsAsync<SpecificationTranslationException>(() =>
        repository.ListAsync(rule));

    var error = Assert.Single(exception.Errors);
    Assert.Equal("ef-core-translation-failed", error.Code);
    Assert.Equal(OrderRules.Ids.CustomerNamedIgnoringCase, error.RuleId);
    Assert.Equal("$", error.NodePath);
    Assert.Equal(0, database.CommandCounter.ReaderExecutions);
}
```

Modern EF Core also rejects untranslatable filter expressions rather than
silently evaluating them on the client. Only the top-level projection permits
limited client evaluation. See Microsoft's [client versus server evaluation](https://learn.microsoft.com/en-us/ef/core/querying/client-eval)
guidance.

`ListAsync`, `PageAsync`, `AnyAsync`, and `CountAsync` return materialized
answers. A paged search is fully preflighted before the adapter counts or loads
rows; its count ignores sorting and paging and becomes `Page<T>.TotalResults`.
The adapter's exported API is guarded against accidentally accepting or
returning `IQueryable`:

```csharp symbol="M:FluentSpecifications.EntityFrameworkCore.Tests.OrderFulfilmentExamples.Public_ef_adapter_api_never_returns_or_accepts_iqueryable"
[Fact]
public void Public_ef_adapter_api_never_returns_or_accepts_iqueryable()
{
    var offendingTypes = typeof(RelationalSpecExecutor<>).Assembly
        .GetExportedTypes()
        .SelectMany(PublicApiTypes)
        .Where(ContainsQueryable)
        .ToArray();

    Assert.Empty(offendingTypes);
}
```

The provider's exception is kept in `TranslationError.Exception` and as the
inner exception of `SpecificationTranslationException`. It can name expressions
and model details, so it is never serialized with the error.

When the set itself cannot be queried, no rule is blamed:

```csharp symbol="M:FluentSpecifications.EntityFrameworkCore.Tests.TranslationCauseTests.An_unmapped_entity_is_reported_as_an_unqueryable_set_with_the_EF_reason"
[Fact]
public async Task An_unmapped_entity_is_reported_as_an_unqueryable_set_with_the_EF_reason()
{
    await using var connection = await OpenAsync();
    await using var context = new FilteredDbContext(Options<FilteredDbContext>(connection));
    var repository = new EntityFrameworkRepository<Unmapped>(context);

    var exception = await Assert.ThrowsAsync<SpecificationTranslationException>(() =>
        repository.ListAsync(Spec.For<Unmapped>("unmapped.any", "Any", item => item.Id > 0)));

    var error = Assert.Single(exception.Errors);
    Assert.Equal(EntityFrameworkTranslationErrorCodes.EntitySetUnqueryable, error.Code);
    Assert.Null(error.RuleId);
    Assert.Equal("$", error.NodePath);
    Assert.Contains("not included in the model", error.Exception!.Message, StringComparison.Ordinal);
    Assert.Same(error.Exception, exception.InnerException);
}
```

| Code | Meaning |
| --- | --- |
| `ef-core-provider-not-relational` | The context does not use a relational provider |
| `ef-core-entity-set-unqueryable` | The entity is unmapped or its global filter cannot be translated |
| `ef-core-translation-failed` | One rule cannot be translated |
| `ef-core-composition-translation-failed` | Each rule translates but the composition does not |
| `ef-core-sort-translation-failed` | One sort field cannot be translated |
| `ef-core-search-translation-failed` | The complete search cannot be translated |
| `ef-core-query-filter-guard-missing` | The model has a global query filter, but the context does not register the guard |
| `ef-core-query-filter-bypass-refused` | A rule or sort brings `IgnoreQueryFilters` into the query |
| `ef-core-uninspectable-query-source-refused` | Without the guard only: a rule or sort gets a query, sequence, or predicate from a call |

The codes are constants on `EntityFrameworkTranslationErrorCodes`.

## In-memory success is not translation proof

A domain method or a `StringComparison` overload can work perfectly through
`Matches` and still be unsupported by the provider. Treat translation as a
capability of a particular provider, model, and EF version—not of the C#
expression in isolation.

Captured rule arguments should become database parameters. Do not read mutable
ambient state or clocks from inside a predicate.

## Null semantics can diverge

EF normally adds SQL compensation so nullable comparisons behave more like CLR
two-valued logic. The example proves parity for nullable inequality under the
default mode:

```csharp symbol="M:FluentSpecifications.EntityFrameworkCore.Tests.OrderFulfilmentExamples.Null_inequality_has_matching_clr_and_default_ef_semantics"
[Fact]
public async Task Null_inequality_has_matching_clr_and_default_ef_semantics()
{
    await using var database = await ExampleDatabase.CreateAsync();
    var repository = new EntityFrameworkRepository<Order>(database.Context);
    var rule = CustomerReferenceIsNot("BLOCKED");
    var inMemoryIds = database.VisibleSeedOrders
        .Where(rule.Matches)
        .Select(order => order.Id)
        .Order()
        .ToArray();

    var databaseIds = (await repository.ListAsync(rule))
        .Select(order => order.Id)
        .Order()
        .ToArray();

    Assert.Equal(inMemoryIds, databaseIds);
    Assert.Contains(1, databaseIds); // null != "BLOCKED" under compensated semantics
    Assert.DoesNotContain(4, databaseIds);
}
```

Enabling relational null semantics deliberately changes that result. Read
[EF Core query null semantics](https://learn.microsoft.com/en-us/ef/core/querying/null-comparisons)
before changing the option, and test the exact predicates your application
depends on.

## Strings belong to the database collation

Case and accent behavior comes from the column or database collation. EF does
not translate `string.Equals` overloads that take `StringComparison`, because
it cannot infer an appropriate collation. Calling `ToLower` to force equality
can also prevent index use. See [collations and case sensitivity](https://learn.microsoft.com/en-us/ef/core/miscellaneous/collations-and-case-sensitivity).

Tests should state the provider-specific result rather than naming it as a
universal string rule.

## Navigations do not imply Include

Guard optional navigations explicitly when the rule must behave safely in
memory. SQL translation may null-propagate an unsafe-looking navigation access,
which can otherwise create a difference between CLR and database behavior.

A navigation predicate filters; it does not request eager loading. The example
verifies that the related customer is not populated merely because the rule
mentioned it, and that list materialization is no-tracking.

## Global filters still apply

`Always<T>()` means the specification adds no restriction. It does not bypass
tenant, soft-delete, or other EF model filters. Repositories should never rely
on a specification to neutralize those safety boundaries.

One `IgnoreQueryFilters` call anywhere in an EF Core query removes the filters from
the whole query. A rule can bring one in without showing it, for example through a
helper method that returns a query. The guard therefore checks the query that EF Core
is about to compile, after EF Core has evaluated captured values and inlined captured
queries. If the call is there, whatever route it took, the query is refused before its
command runs:

```csharp symbol="M:FluentSpecifications.EntityFrameworkCore.Tests.TenantIsolationTests.The_guard_finds_a_bypass_inside_a_helper_and_names_the_rule"
[Fact]
public async Task The_guard_finds_a_bypass_inside_a_helper_and_names_the_rule()
{
    await using var database = await TenantDatabase.CreateAsync();
    var context = database.Context;
    var repository = new EntityFrameworkRepository<Account>(context);
    var probe = new Probe();
    var harmless = Spec.For<Account>("account.any", "Any", account => account.Id > 0);
    var bypass = Spec.For(BypassRuleId, "Bypass", Uninspectable("helper method", context, probe));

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
```

This applies to every named filter, including ones such as soft delete. Code
that must ignore a filter belongs in infrastructure, outside the repository. The guard
does not affect queries that the application runs itself.

A call that is visible in the rule or in captured data is reported before EF Core
evaluates anything:

```csharp symbol="M:FluentSpecifications.EntityFrameworkCore.Tests.TenantIsolationTests.A_rule_that_ignores_query_filters_is_refused_before_any_command(System.String)"
[Theory]
[MemberData(nameof(BypassRoutes))]
public async Task A_rule_that_ignores_query_filters_is_refused_before_any_command(string route)
{
    await using var database = await TenantDatabase.CreateAsync();
    var repository = new EntityFrameworkRepository<Account>(database.Context);
    var rule = Spec.For(BypassRuleId, "Bypass", Bypass(route, database.Context));

    var exception = await Assert.ThrowsAsync<SpecificationTranslationException>(() =>
        repository.ListAsync(rule));

    var error = Assert.Single(exception.Errors);
    Assert.Equal(EntityFrameworkTranslationErrorCodes.QueryFilterBypass, error.Code);
    Assert.Equal(BypassRuleId, error.RuleId);
    Assert.Equal("$", error.NodePath);
    Assert.Empty(database.Commands.Executed);
}
```

### What rules can use

With the guard, a rule can use whatever EF Core can translate:

| In a rule or sort | Result |
| --- | --- |
| Captured lists, sets, strings, queries, and predicate expressions | Accepted |
| `context.Others.Any(...)`, `context.Set<T>()`, and LINQ or EF Core operators | Accepted |
| A helper that returns a list, a query, or a predicate expression | Accepted |
| Your own query extension method, such as `context.Orders.Active()` | Accepted |
| A method mapped with `HasDbFunction` | Accepted |
| Anything that brings `IgnoreQueryFilters` into the repository's query (for separate subqueries, see [what the guard does not cover](#what-the-guard-does-not-cover)) | Refused |
| `IgnoreQueryFilters` written in the rule, or in a query that it captures in a variable, even if only a helper uses it | Refused |

The repository reads a captured variable or property that could hold a query, such as an
`IQueryable<T>`, a predicate, or a list, once per rule in each operation. It gives EF Core
that value for the check, the count, and the rows, so a change in between has no effect. A
property that throws is reported with the rule and the member. Captured lists and values
are still sent as parameters, never as literals in the SQL, and the query returns the same
rows as in plain EF Core. Parameter names and the number of parameters can differ. Known
differences:

- An array element that could hold a query, as in `buckets[1].Contains(a.Id)` or
  `a.Id.Equals(objs[0])`, is named `@Value` where plain EF Core uses `@p`.
- A captured conditional, as in `(flag ? listA : listB).Contains(a.Id)`, gets different
  parameter names.
- One list instance that two composed rules capture becomes one parameter, where plain
  EF Core sends two.
- One computed property that two rules use becomes two parameters, where plain EF Core
  sends one.
- An explicit cast on a `static readonly` collection, as in
  `((IEnumerable<int>)Ids).Contains(a.Id)`, is sent as parameters, where plain EF Core
  inlines constants.

EF Core evaluates helpers and other properties while it prepares a query. The adapter
prepares each query once before running it, so that code runs at least twice, and a
helper that queries the database does so each time. Call an expensive helper before
defining the rule and capture the result. An uncorrelated scalar subquery written in plain
LINQ, such as `db.Invoices.Any()` combined with a condition on the row, also runs at least
twice: once in the preflight and again in execution.

### What the guard does not cover

The guarantee is that `IgnoreQueryFilters` in a rule or sort cannot remove a global
filter from the query that the repository runs. It is not a sandbox:

- Code in a rule can run commands and load data of its own, including rows that a
  filter would hide, while EF Core prepares the query. It does so even if the query is
  then refused. It can also change a value that the filter reads, such as the current
  tenant.
- Raw SQL inside a subquery, such as `Database.SqlQueryRaw`, can read hidden rows to
  decide which visible rows match.
- A subquery that does not reference the row is run by EF Core as its own command, which
  the guard does not check. For example, a rule can ask whether any account matches a
  predicate that a helper returns. If that predicate calls `IgnoreQueryFilters`, the
  separate command can read hidden rows to decide whether visible rows match. The same
  applies inside an `Include` filter, or when the helper returns the query. No filtered-out
  row is returned, and the repository's own query keeps its filter.
  [Inspection only](#running-without-the-guard) refuses these rules.
- If one of your filter definitions itself calls `IgnoreQueryFilters`, EF Core also
  drops the filters from the parts of the query that follow it.
- Other EF Core query interceptors and replaced services can rewrite a query after the
  guard has checked it.
- `RelationalSpecTranslator<T>.Prepare` returns an expression. A query that you build
  from it is your own and is not guarded. The expression keeps the captured queries and
  sequences from when it was prepared.

Do not build rules from untrusted input.

### Running without the guard

With `UseInternalServiceProvider`, EF Core requires interceptors to be registered as
`ISingletonInterceptor` services in that provider. The guard cannot be registered that way:
its interceptor is internal, and the repository detects the guard only through the
interceptor list of the context options. Such applications must opt out.
If you cannot register the guard, you can accept a weaker check explicitly:

```csharp symbol="M:FluentSpecifications.EntityFrameworkCore.Tests.QueryFilterGuardRegistrationTests.The_opt_out_runs_with_inspection_only"
[Fact]
public async Task The_opt_out_runs_with_inspection_only()
{
    await using var database = await TenantDatabase.CreateAsync(isGuarded: false);
    var repository = new EntityFrameworkRepository<Account>(
        database.Context,
        MissingQueryFilterGuard.InspectRulesOnly);

    var accounts = await repository.ListAsync(Spec.Always<Account>());

    Assert.Equal([OwnAccountId], accounts.Select(account => account.Id));
    Assert.Throws<ArgumentOutOfRangeException>(() =>
        new EntityFrameworkRepository<Account>(database.Context, (MissingQueryFilterGuard)99));
}
```

The adapter then only inspects rules. It cannot see what a call returns, so it refuses
these rules with `ef-core-uninspectable-query-source-refused`:

| Refused without the guard | Assign this to a variable and use the variable |
| --- | --- |
| `Ids().Contains(x.Id)` where `Ids()` returns `List<int>`, `IReadOnlyList<int>`, or another unsealed or interface type | The list. A method that returns `int[]` is accepted as it is |
| `context.Orders.Active().Any(...)` with your own extension method | The complete query, `context.Orders.Active()` |
| `context.Orders.Where(IsActive())` or `x.Orders.AsQueryable().Any(IsActive())` | The predicate expression |
| `lookup["key"].Contains(x.Id)` | The group, copied to a list |
| `context.Set<T>(name)` with a captured name | The set |
| `list[0].Query.Any(...)` | The query |
| `factory().Any(...)` with a captured `Func<IQueryable<T>>` | The query that it returns |
| `queue.Peek().Any(...)` with a captured `Queue<IQueryable<T>>` | The query that it returns |
| A captured query with `Include(x => x.Items)` | The query without `Include`, which has no effect inside a rule |

Captured queries, predicates, arrays, `List<T>`, `Dictionary<TKey, TValue>`, and immutable
collections need no change: the adapter gives EF Core the values that it inspected, so a
property or variable that changes later cannot remove the filters. It cannot copy other
mutable collections, such as `Queue<T>`, so capture the query that you need from them.

This is still a weaker check. The adapter has to predict which parts of a rule EF Core
will use as a query, and nothing checks the prediction. The guard reads the query that
EF Core compiles, so it does not depend on one.

## Provider limits are real

SQLite is a useful relational test provider, but it has scalar limitations. In
particular, ordering and comparison for types including `DateTimeOffset`,
`decimal`, and `TimeSpan` can be unsupported. See the official [SQLite provider
limitations](https://learn.microsoft.com/en-us/ef/core/providers/sqlite/limitations).

The adapter turns the demonstrated `DateTimeOffset` comparison failure into a
structured translation error:

```csharp symbol="M:FluentSpecifications.EntityFrameworkCore.Tests.OrderFulfilmentExamples.Provider_specific_scalar_limit_is_a_structured_translation_error"
[Fact]
public async Task Provider_specific_scalar_limit_is_a_structured_translation_error()
{
    await using var database = await ExampleDatabase.CreateAsync();
    var repository = new EntityFrameworkRepository<Order>(database.Context);
    var rule = ProviderTimestampBefore(DateTimeOffset.UtcNow);

    var exception = await Assert.ThrowsAsync<SpecificationTranslationException>(() =>
        repository.ListAsync(rule));

    var error = Assert.Single(exception.Errors);
    Assert.Equal(OrderRules.Ids.ProviderTimestampBefore, error.RuleId);
    Assert.Equal("$", error.NodePath);
}
```

## What the SQLite suite does not prove

SQLite in-memory exercises a real relational translator and database. It does
not establish SQL Server, PostgreSQL, or production-schema conformance. EF's
InMemory provider is used here only to prove that the relational adapter rejects
a non-relational context—not to validate query semantics.

Microsoft recommends testing important queries against the actual production
database and discourages the InMemory provider as a query fake. See [choosing a
testing strategy](https://learn.microsoft.com/en-us/ef/core/testing/choosing-a-testing-strategy)
and the [provider matrix](https://learn.microsoft.com/en-us/ef/core/providers/).
