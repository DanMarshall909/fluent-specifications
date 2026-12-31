---
title: Migrating
description: Move from 2.x to 3.0 by renaming negation and rule definitions, and from 1.x to 2.0 by moving to .NET 11 and accounting for changed failure shapes and repository behaviour.
order: 10
section: Reference
---

## Migrating from 2.x to 3.0

3.0.0 changes how rules are written, not what they do. Rule IDs, failure
shapes, node paths, translation error codes, and serialized results are the
same as in 2.0, so nothing stored or sent to a client changes.

3.0.0 and 3.0.1 have the same requirements as 2.0: `net11.0`, C# 15, and EF
Core 11 for the EF Core package. From 3.1.0 every package also has a `net10.0`
build, which needs C# 14 and, for the EF Core package, EF Core 10. Upgrade every
package to the same version together.

### Breaking changes

| Change | What to do |
| --- | --- |
| `AndNot` and `OrNot` are removed from `Spec<T>` and from searches | Write `And.Not` and `Or.Not`: `Paid.AndNot(Suspended)` becomes `Paid.And.Not(Suspended)`, and the generated `Paid.AndNot.Suspended` becomes `Paid.And.Not.Suspended` |
| `Spec.Define` is renamed `Spec.For` | Replace `Spec.Define` with `Spec.For`; the arguments are unchanged |
| `SearchField.Define` is renamed `SearchField.For` | Replace `SearchField.Define` with `SearchField.For`; the arguments are unchanged |
| `Spec<T>.Named` takes an optional name and a compiler-supplied `declaringMember` | Source compiles unchanged. Recompile any assembly built against 2.x, which otherwise fails with `MissingMethodException`. Passing `name: null` now infers the name instead of throwing |
| The generator adds a nested `Ids` class to every catalog | Nothing, unless code inside a catalog refers to something else called `Ids`, which now means the nested class: qualify that reference. A catalog that declares its own `Ids` member is left alone |
| The generator warns with `FSPEC008` when two catalogs in a project declare the same rule ID | Give each rule its own ID. A build that treats warnings as errors fails until you do, or until you suppress the warning where sharing is intended |

The first three are a find-and-replace across the solution. Generated catalogs
need no other change: the rule members they generate already follow `And.Not`
and `Or.Not`.

### Negation reads as separate words

`Not` is now a member of the connector, so a chain keeps `And`, `Or`, and `Not`
apart. The rule tree, the rendering, and the diagnostics are the ones `AndNot`
and `OrNot` produced:

```csharp symbol="M:FluentSpecifications.Examples.OrderFulfilment.ShippingExamples.ReadyToShip"
public static Spec<Order> ReadyToShip() =>
    CanShip.And.HighPriority.And.Not.Suspended;
```

### Definitions can drop the name

`Spec.For` and `Named` name a rule after the property or method that declares
it, so a definition no longer has to repeat it. Definitions that pass a name
keep it:

```csharp symbol="P:FluentSpecifications.Examples.OrderFulfilment.OrderRules.HasDeliveryAddress"
public static Spec<Order> HasDeliveryAddress =>
    Spec.For<Order>(
        "order.has-delivery-address",
        order => order.HasDeliveryAddress);
```

```csharp symbol="P:FluentSpecifications.Examples.OrderFulfilment.OrderRules.CanShip"
[Expose]
public static Spec<Order> CanShip =>
    Paid
        .And(HasDeliveryAddress)
        .And.Not(Suspended)
        .Named(
            "order.can-ship",
            failure: "The order is not ready to ship.");
```

The ID stays explicit, so renaming a member renames the rule without changing
its ID. [Defining rules](/docs/defining-rules/) has the details.

### Also in 3.0

These need no change to existing code:

- Each catalog has generated constants for its rule IDs, such as
  `OrderRules.Ids.Paid`, so tests and client mappings stop repeating the string.
- A rule read directly from its catalog, such as `OrderRules.Paid.Matches(order)`,
  is no longer compiled on every access. Rules whose predicates differ only in
  the values they captured share one compiled form.
- `Matches` and `Check` evaluate a chain of any depth. A chain of 100,000 rules
  built with `Spec.AllOf` used to overflow the stack.

## Migrating from 1.x to 2.0

### EF Core with query filters: add one line

If you use the EF Core package and any entity has a global query filter, register the
query filter guard, or the repository refuses every rule with
`ef-core-query-filter-guard-missing`:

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

[The EF Core guide](/docs/ef-core/#global-filters-still-apply) says what it guarantees.

### Requirements

2.0.0 targets `net11.0` only and is built with C# 15. The EF Core package
requires EF Core 11. Releases up to 3.0.1 keep those requirements. From 3.1.0
every package also has a `net10.0` build, so a project on .NET 10 can move
straight from 1.1.0 to 3.1.0 or later and apply the changes on this page.

The Repositories, Expressions, and EntityFrameworkCore packages are first published
at 2.0.0, and have a .NET 10 build from 3.1.0. Rows below
about the EF adapter matter only if you built it from source, for example as the
unreleased development version 1.2.0. Keep all packages on the same version.

### Breaking changes

| Change | What to do |
| --- | --- |
| 2.0.0 to 3.0.1 contain only `net11.0` assets and require EF Core 11 | Upgrade the application to .NET 11, or go to 3.1.0 or later, which also runs on .NET 10 with EF Core 10 |
| A `spec.not` failure now has causes | Code that expects an empty list must read or ignore them |
| `RuleFailureKind` gains `Matched` | Handle it in exhaustive switches |
| `a.Or.b.Or.c` reports one `spec.or` group with three causes | Do not rely on nested groups or their node paths |
| `EvaluationError` gains `ExceptionType` and `ExceptionMessage` | Update positional deconstruction |
| `EvaluationError.Exception` is nullable and `null` after deserialization | Handle the missing exception, or use the two text members |
| `CheckOutcome`, `DiagnosticMode`, `RuleFailureKind`, and `SearchSortDirection` serialize as names | Update readers that expect numbers; .NET readers still accept numbers |
| `CheckResult` rejects an outcome that contradicts its failures and errors, and diagnostic records reject nulls and undefined enum values | Fix test doubles that build such results |
| `EvaluationError.ToString()`, equality, and hash code omit the exception | Compare or log `Exception` explicitly where you need it |
| The EF adapter refuses a model with query filters when the guard is not registered, with `ef-core-query-filter-guard-missing` | Add `UseSpecificationQueryFilterGuard()` to the context's options |
| The EF adapter refuses rules and sorts that bring `IgnoreQueryFilters` into a query, with `ef-core-query-filter-bypass-refused` | Move that query into infrastructure |
| Unmapped entities and untranslatable global filters report `ef-core-entity-set-unqueryable` | Update code that matches error codes |
| `SpecificationTranslationException` has an inner exception | Check that logging it is acceptable |

The starter package, rule definitions, composition syntax, searches, and the
`IReadRepository<T>` contract are unchanged.

### Negation

In 1.x the negation failure said only that some rule was expected not to match.
In 2.0 it names the rule:

```csharp symbol="M:FluentSpecifications.Core.Tests.NegationDiagnosticTests.Failed_negation_identifies_the_negated_rule_as_its_cause"
[Fact]
public void Failed_negation_identifies_the_negated_rule_as_its_cause()
{
    var rule = Paid.And.Not(Archived);

    var result = rule.Check(new Order(Paid: true, Archived: true));

    var negation = Assert.Single(result.Failures);
    Assert.Equal(Spec.NegationRuleId, negation.RuleId);
    Assert.Equal(RuleFailureKind.Negation, negation.Kind);
    var negated = Assert.Single(negation.Causes);
    Assert.Equal(RuleFailureKind.Matched, negated.Kind);
    Assert.Equal("order.archived", negated.RuleId);
    Assert.Equal("Archived", negated.Name);
    Assert.Equal("Archived matched.", negated.Message);
    Assert.Equal("$.right.not", negated.NodePath);
    Assert.Equal(ArchivedContextValue, negated.Context[ArchivedContextKey]);
}
```

### Evaluation errors

```csharp symbol="M:FluentSpecifications.Core.Tests.CheckResultSerializationTests.The_original_exception_stays_available_in_process_and_out_of_the_text"
[Fact]
public void The_original_exception_stays_available_in_process_and_out_of_the_text()
{
    var error = Assert.Single(Broken.Check(new Order()).Errors);

    Assert.IsType<InvalidOperationException>(error.Exception);
    Assert.Equal(ErrorMessage, error.ExceptionMessage);
    Assert.DoesNotContain(ErrorMessage, error.ToString(), StringComparison.Ordinal);
    Assert.DoesNotContain("TargetSite", JsonSerializer.Serialize(error), StringComparison.Ordinal);
}
```

### Scripts

Contributors: the release scripts are now bash, and the `.ps1` files forward to
them. The parameters are unchanged. The wrappers need bash, which Git for
Windows provides. They report failure through `$LASTEXITCODE` instead of throwing.
