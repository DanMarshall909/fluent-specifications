---
title: Migrating from 1.x to 2.0
description: Move to .NET 11 and account for the changes in failure shapes, translation errors, serialized results, and repository behaviour in version 2.0.
order: 10
section: Reference
---

## EF Core with query filters: add one line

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

## Requirements

2.0.0 targets `net11.0` only and is built with C# 15. The EF Core package
requires EF Core 11. Projects on .NET 10 should stay on 1.1.0 of
`DanMarshall.FluentSpecifications`.

The Repositories, Expressions, and EntityFrameworkCore packages are first published
at 2.0.0 and require .NET 11, so there is no .NET 10 version of them. Rows below
about the EF adapter matter only if you built it from source, for example as the
unreleased development version 1.2.0. Keep all packages on the same version.

## Breaking changes

| Change | What to do |
| --- | --- |
| Packages contain only `net11.0` assets; EF Core 11 is required | Upgrade the application, or stay on 1.1.0 of the starter package |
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

## Negation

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

## Evaluation errors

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

## Scripts

Contributors: the release scripts are now bash, and the `.ps1` files forward to
them. The parameters are unchanged. The wrappers need bash, which Git for
Windows provides. They report failure through `$LASTEXITCODE` instead of throwing.
