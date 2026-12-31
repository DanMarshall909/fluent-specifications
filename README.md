# Fluent Specifications

**Specifications for modern C#.**

Fluent Specifications is a C# implementation of the Specification Pattern
designed around terse domain language, structured explanations, and repository
boundaries that do not leak `IQueryable`.

Read the polished documentation at
[fluent-specifications.danmarshall.dev](https://fluent-specifications.danmarshall.dev).

## Install

Version 3.1.0 runs on .NET 10 and .NET 11 and needs C# 14 or later. The EF Core
package uses EF Core 10 on .NET 10 and EF Core 11 on .NET 11. Coming from 2.x or
1.x? Read the
[migration guide](https://fluent-specifications.danmarshall.dev/docs/migrating/).

```shell
dotnet add package DanMarshall.FluentSpecifications
```

One package installs the `Spec<T>` and provider-neutral search runtime plus the
source generator that produces fluent rules plus opt-in fields, search phrases,
and domain properties such as `order.CanShip`.

Optional packages add to the starter without becoming its dependencies. Install the generic read boundary when application code should
depend on a provider-neutral repository:

```shell
dotnet add package DanMarshall.FluentSpecifications.Repositories --version 3.1.0
```

For an EF Core implementation, add the infrastructure package:

```shell
dotnet add package DanMarshall.FluentSpecifications.EntityFrameworkCore --version 3.1.0
```

The EF package brings the starter package, repository contract, and expression
translator as normal package dependencies. The source generator comes with the
starter package and also runs in projects that reference it only indirectly. Custom provider authors can reference
`DanMarshall.FluentSpecifications.Expressions` directly when they need the
parameter-rebound expression plan without EF Core.

### Zero third-party package dependencies

The package has **zero third-party package dependencies**. Its NuGet dependency
list is empty: the runtime uses the .NET platform, and the generator uses the
Roslyn compiler APIs supplied by Microsoft's C# toolchain. It neither downloads
nor bundles another vendor's runtime or compiler assemblies.

## Readable at the call site

The primary search example is fully generated from the entity's rule and field
catalogs—without a lambda, string field name, operator overload, `DbSet`, or
`IQueryable`:

```csharp symbol="M:FluentSpecifications.Examples.OrderFulfilment.ShippingExamples.PriorityShipping|local:priorityOrders"
var priorityOrders = Order.Search
    .Matching.CanShip.And.HighPriority
    .Sorted.By.CreatedAt.Desc
    .Then.By.Id.Asc;
```

The example application composes an immutable rule without overloaded Boolean
operators:

```csharp symbol="M:FluentSpecifications.Examples.OrderFulfilment.ShippingExamples.ReadyToShip"
public static Spec<Order> ReadyToShip() =>
    CanShip.And.HighPriority.And.Not.Suspended;
```

Important argument-free rules can become opt-in domain properties:

```csharp symbol="M:FluentSpecifications.Examples.OrderFulfilment.ShippingExamples.ShouldDispatch(FluentSpecifications.Examples.OrderFulfilment.Order)"
public static bool ShouldDispatch(Order order)
{
    if (order.CanShip)
    {
        return true;
    }

    return false;
}
```

Routine application code does not need `IsSatisfiedBy`, `Satisfies`, expression
plumbing, or a query provider.

## One named rule tree

Catalog rules retain stable identity, metadata, and their underlying Boolean
structure:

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

The same `Spec<T>` supports short-circuiting in-memory evaluation, complete or
short-circuit diagnostics, safe rendering, provider-neutral traversal, and
infrastructure translation.

## Persistence stays behind a provider-neutral repository

The optional repository extension defines `IReadRepository<T>`, a generic,
read-only contract whose providers accept rules or searches and return
materialized answers. Applications can depend on it directly or add a domain
name:

```csharp symbol="T:FluentSpecifications.Examples.OrderFulfilment.IOrderRepository"
public interface IOrderRepository : IReadRepository<Order>
{
}
```

The EF Core adapter supplies `EntityFrameworkRepository<T>` as one
implementation; another database, an HTTP service, or an in-memory provider can
implement the same contract without referencing EF.

The EF implementation preflights translation and materializes `List`, `Page`,
`Any`, or `Count` operations. Unsupported filters or sorts produce structured
translation errors before a `SELECT`; they never trigger implicit client-side
filtering.

If your model has global query filters, such as tenant isolation, add
`UseSpecificationQueryFilterGuard()` to the context's options. The repository refuses
to run without it. The guard checks each query when EF Core compiles it and refuses one
into which a rule or sort has brought `IgnoreQueryFilters`, before that query's command
runs. It protects the filters on the repository's query. It does not sandbox rules:
[code that a rule calls can still run commands and read data](https://fluent-specifications.danmarshall.dev/docs/ef-core/#what-the-guard-does-not-cover).
The public API does not accept or return `IQueryable`.

The repository package also ships `InMemoryReadRepository<T>` for fast tests
and small data sets. It is not database-equivalent: it applies no query filters
and uses CLR comparison semantics.

## Explanations that cross a process boundary

`Check` returns a `CheckResult` that round-trips through `System.Text.Json` with
default options. A failed negation names the rules that matched, so a refusal
can be reported as stable rule IDs.

Read the [repository guide](https://fluent-specifications.danmarshall.dev/docs/repositories/)
for contract semantics and alternative-provider guidance. The
[EF Core guide](https://fluent-specifications.danmarshall.dev/docs/ef-core/)
covers null semantics, collations, navigations, global filters, provider
limitations, and the limits of SQLite-based testing.

## Projects

- `FluentSpecifications.Core` — immutable rule tree, evaluation, diagnostics,
  traversal, and translation contracts.
- `FluentSpecifications.Generators` — connector and domain extension
  properties plus compile-time diagnostics.
- `FluentSpecifications.Expressions` — parameter-rebound expression plans
  without `InvocationExpression`.
- `FluentSpecifications.Repositories` — optional provider-neutral
  `IReadRepository<T>` contract and in-memory implementation.
- `FluentSpecifications.EntityFrameworkCore` — relational translation
  preflight, a query filter guard, and an `EntityFrameworkRepository<T>`
  implementation for infrastructure.
- `OrderFulfilment` — the executable domain example used throughout the tests
  and documentation.
- `FluentSpecifications.Docs` — Roslyn-based extraction of real source symbols
  into Markdown and the Astro landing page.

## Prior art and acknowledgements

Fluent Specifications is informed by the original Specification pattern and by
practical lessons from several libraries and policy systems:

- [Ardalis.Specification](https://github.com/ardalis/Specification), created by
  Steve Smith, demonstrated reusable named specifications and small repository
  surfaces;
- [Spring Data JPA Specifications](https://docs.spring.io/spring-data/jpa/reference/jpa/specifications.html)
  keeps criteria separate from repository execution;
- [RulerZ](https://github.com/K-Phoen/rulerz) demonstrates a provider-neutral
  rule model compiled for different targets;
- [Happyr Doctrine Specification](https://github.com/Happyr/Doctrine-Specification)
  illustrates both repository-owned application and the tension created when
  Boolean rules also carry query modifiers;
- [Konform](https://github.com/konform-kt/konform),
  [NSpecifications](https://github.com/miholler/NSpecifications), and
  [spec-pattern](https://github.com/thiagodp/spec-pattern) informed structured
  results, expression composition, and explicit composite trees;
- [Cedar](https://github.com/cedar-policy/cedar) and
  [Open Policy Agent](https://github.com/open-policy-agent/opa) informed stable
  rule identity, explicit errors, preparation, and traceability; and
- an internal Kotlin implementation Dan used while working at Reapit showed
  how much terse, fluent domain language matters at ordinary call sites.

These are influences, not compatibility targets. Fluent Specifications keeps a
deliberately narrower Boolean core and does not copy their APIs.

## Documentation that cannot drift quietly

Every fenced C# sample in the documentation carries a canonical Roslyn
documentation ID in its fence metadata. `npm run snippets:sync` resolves those
symbols—including overload signatures—and regenerates the fence bodies from
the repository. Missing, ambiguous, or stale extracts fail
`npm run snippets:check`.

The documentation site is authored as Markdown under `src/content/docs`, built
with Astro into `docs/`, and published by GitHub Actions under
`gh-pages:/docs`. Both `CNAME` copies target `fluent-specifications.danmarshall.dev`,
matching the deployment style used by Dan's blog.

## Build and test

Restore with `dotnet restore FluentSpecifications.slnx` and `npm ci`.

Run the complete .NET suite with `dotnet test FluentSpecifications.slnx
--configuration Release --no-restore -m:1 -nr:false`. Run `npm test` to verify
snippet freshness, Markdown contracts, the production Astro build, metadata,
custom-domain artifacts, and internal links.

Release scripts are bash (`eng/*.sh`, `publish.sh`), with PowerShell wrappers of
the same names. See [CONTRIBUTING.md](CONTRIBUTING.md).

`DanMarshall.FluentSpecifications` is the public starter package. Its .NET 10
releases are 1.0.0 and 1.1.0. The repository, expressions, and EF Core packages
are first published at 2.0.0. Versions 2.0.0 to 3.0.1 of every package require
.NET 11. From 3.1.0 every package has a .NET 10 build and a .NET 11 build.
Maintainers select the next version explicitly in each packable project, and the pack script rejects a mismatch before producing
artifacts. CI reads the exact effective `PackageVersion` rather than deriving a
version from Git history.

NuGet publication is a manual workflow with an explicit requested version. The
publisher checks every package ID against NuGet.org before packing or requesting
credentials. Existing package lines accept only the immediate next patch,
minor, or major SemVer transition; a new extension may begin at the current
coordinated suite version.

If a run publishes only part of the suite, fix the cause and run the workflow
again for the same version. It pushes the packages that are missing and skips
those already published, after checking that the ID, version, dependencies, and
file list of each listed package match the new build. It does not compare the
compiled code, so run it from the source that the published packages came from.
The checked-in [SPECIFICATION.md](SPECIFICATION.md), isolated package-consumer
tests, and executable conformance suites define the contract.

NuGet releases use Trusted Publishing. GitHub exchanges a short-lived OIDC
identity for a temporary NuGet.org credential immediately before publication;
the repository stores no long-lived publishing API key.
