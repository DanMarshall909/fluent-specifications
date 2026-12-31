---
title: Reference and boundaries
description: Review the public concepts, generated syntax, package responsibilities, diagnostics, translation errors, and deliberate non-goals of version one.
order: 8
section: Reference
---

Fluent Specifications keeps a narrow center: an immutable, named Boolean tree
over one candidate type. The surrounding packages add syntax, diagnostics, and
infrastructure translation without changing that meaning.

## Core concepts

| Concept | Responsibility |
| --- | --- |
| `Spec<T>` | Immutable Boolean rule and composition surface |
| `Spec.For` | Create a named leaf from an expression |
| `Spec.Always<T>()` | Explicit rule that always passes |
| `Spec.Never<T>()` | Explicit rule that never passes |
| `Spec.AllOf` | Conjunction over a single immutable snapshot |
| `Spec.AnyOf` | Disjunction over a single immutable snapshot |
| `Matches` | Fast, short-circuiting in-memory Boolean evaluation |
| `Check` | Structured complete or short-circuit diagnostics |
| `Named` | Add a domain boundary without discarding child rules |
| `Accept` | Provider-facing traversal over the closed rule tree |
| `Order.Search` | Generated, provider-neutral search entry point |
| `Order.Rules` | Explicit generated rule catalog for dynamic composition |
| `Order.Fields` | Strongly typed generated field catalog |
| `Search<T>` | Immutable filter, ordering, and optional paging description |
| `Page<T>` | Materialized results plus page and total metadata |
| `IReadRepository<T>` | Optional provider-neutral materializing read contract |
| `InMemoryReadRepository<T>` | The contract over objects in memory, without database semantics |

The retained node kinds are `Always`, `Never`, `Leaf`, `Named`, `And`, `Or`, and
`Not`. `And.Not`, `Or.Not`, `AllOf`, and `AnyOf` are construction conveniences
that normalize to those nodes.

## Generated language

| Catalog member | Generated connector form |
| --- | --- |
| `HighPriority` | `rule.And.HighPriority` |
| `Suspended` | `rule.And.Not.Suspended` |
| `WorthAtLeast(int)` | `rule.And.WorthAtLeast(10_000)` |
| grouped or dynamic rule | `rule.And(otherRule)` |
| `[Expose] CanShip` | `order.CanShip` |
| inferred search rule | `Order.Search.Matching.CanShip` |
| primary field ordering | `.Sorted.By.CreatedAt.Desc` |
| tie-break ordering | `.Then.By.Id.Asc` |
| one-based page | `.Page(2).OfSize(50)` |

The first version deliberately does not overload Boolean operators and does not
implicitly convert between specifications, expressions, delegates, or Boolean
values.

## Project responsibilities

| Project | Owns | Must not own |
| --- | --- | --- |
| `FluentSpecifications.Core` | Rule tree, immutable searches, generated-field descriptors, pages, evaluation, diagnostics, traversal contracts | EF or query-provider types |
| `FluentSpecifications.Generators` | Catalog discovery and rule, field, and search extension members | Runtime query execution |
| `FluentSpecifications.Expressions` | Parameter-rebound expression plans | `IQueryable` application |
| `FluentSpecifications.Repositories` | Provider-neutral materializing read contract and in-memory implementation | Provider or deferred-query types |
| `FluentSpecifications.EntityFrameworkCore` | Relational preflight and `IReadRepository<T>` implementation | Application repository policy |
| `FluentSpecifications.Docs` | Roslyn symbol extraction and Markdown synchronization | Business-rule execution |

Dependencies point inward. Core has no reference to the repository contract or
a provider adapter. The repository contract depends only on Core; EF Core
depends on that contract and supplies one implementation.

## NuGet packages

The 3.1.0 suite publishes four coordinated packages, each with a .NET 10 build and a .NET 11 build:

| Package | Contents | Direct package dependencies |
| --- | --- | --- |
| `DanMarshall.FluentSpecifications` | Core runtime and source generator | None |
| `DanMarshall.FluentSpecifications.Repositories` | `IReadRepository<T>` and `InMemoryReadRepository<T>` | Starter package |
| `DanMarshall.FluentSpecifications.Expressions` | Parameter-rebound expression translator | Starter package |
| `DanMarshall.FluentSpecifications.EntityFrameworkCore` | Relational executor and repository implementation | Starter, repository, expressions, and EF Core Relational |

The starter package began at 1.0.0 and retains **zero third-party package
dependencies**. The optional extensions are first published at 2.0.0 and do not
become transitive dependencies of the starter. Versions 2.0.0 to 3.0.1 of every
package require .NET 11; .NET 10 is supported again from 3.1.0. Installing the
EF package brings the repository and expression assemblies plus Microsoft's
relational EF Core runtime: EF Core 10 on .NET 10 and EF Core 11 on .NET 11. The starter's source generator runs in projects that reference it
directly or through an extension.

Maintainers select one coordinated SemVer explicitly in every packable project.
The package-suite script reads each effective `PackageVersion`, rejects any
mismatch, and produces all `.nupkg` and `.snupkg` artifacts together. Existing
package lines accept only the immediate next patch, minor, or major transition;
a new extension may begin at the current suite version.

Publication is an explicitly dispatched GitHub Actions workflow whose requested
version must match the projects. Before requesting a credential, it compares
every package ID with NuGet.org. A version is accepted if it is the next release,
or if it is already the newest release of that ID, which lets a partly published
suite resume.

Running the workflow again for the same version pushes only the missing packages.
For each package already listed, it first compares the ID, version, dependency
groups, and file list with the new build, and pushes nothing if they differ.
Compiled code and symbol packages are not compared or pushed again, so resume
from the source of the published packages. A package that NuGet.org refuses as a
duplicate before listing it counts as already published. One refused package does
not stop the others, and the run ends with a summary of all four.

The version gate, pack, and publish steps are bash scripts,
`Assert-NextPackageVersion.sh`, `Pack-PackageSuite.sh`, and
`Publish-PackageSuite.sh` in `eng/`, with PowerShell wrappers of the same
names. The wrappers return the exit code of the bash script instead of throwing,
so check `$LASTEXITCODE` after calling one.

Releases use NuGet.org Trusted Publishing. The publisher requests a short-lived
OIDC credential immediately before pushing the packages, so no long-lived NuGet
API key is stored in the repository or its CI settings.

## Failure types

| Type | Meaning |
| --- | --- |
| `RuleFailure` | A predicate returned `false` as a normal business result |
| `EvaluationError` | A predicate threw during diagnostic evaluation |
| `SpecificationEvaluationException` | Fast Boolean evaluation could not produce a result |
| `TranslationError` | Infrastructure could not prepare a provider plan |
| `SpecificationTranslationException` | A failed plan was requested for execution |

Translation errors carry a stable code, node path, and rule ID when a specific
leaf is responsible. The library's own message contains rule, sort, member, and
type names but no candidate or captured values. The attached `Exception` comes
from the provider, whose text the library does not control: it can contain
expressions, model details, and values. It is excluded from JSON, `ToString()`,
and equality, but logging the `SpecificationTranslationException` prints it as the
inner exception.

The library's own failures use the rule IDs `spec.not`, `spec.or`,
`spec.always`, and `spec.never`, exposed as constants on `Spec`.

| Translation code | Reported by |
| --- | --- |
| `ef-core-*` | [The EF Core adapter](/docs/ef-core/#translation-is-checked-before-execution) |
| `in-memory-sort-field-not-comparable` | `InMemoryReadRepository<T>` |

## Generator diagnostics

| Code | Meaning | Fix |
| --- | --- | --- |
| `FSPEC001` | The catalog is not a top-level, non-generic, static partial class | Make the change the message lists: add `static` or `partial`, remove type parameters, or move the class out of its containing type |
| `FSPEC002` | An exposed rule would hide an instance member of the entity | Rename the rule or the member, or remove `[Expose]` from the rule |
| `FSPEC003` | Generated extension properties require C# 14 or later | Set `<LangVersion>` to 14 or later in the project file |
| `FSPEC004` | A rule member has a shape the generator cannot represent | Make the change the message names: remove a property's `set` accessor, mark a field `readonly`, remove a method's type parameters, or remove `ref` or `out` from the named parameters |
| `FSPEC005` | More than one catalog generates search language for an entity | Keep `GenerateSearch = true` on the one catalog that owns the entity's search and remove it from the others the message names |
| `FSPEC006` | An entity member would hide `Search`, `Rules`, or `Fields` | Rename that member, or remove `GenerateSearch = true` from the catalog |
| `FSPEC007` | A catalog member uses a name reserved for generated search support | Rename that member, or remove `GenerateSearch = true` from the catalog |
| `FSPEC008` | Rules in different catalogs declare the same rule ID (a warning) | Change the ID of one of the rules the message names |

Every message names what is wrong and ends with the change that fixes it, and
each diagnostic links to this table.

Search generation is opt-in for 1.x source compatibility. Mark the one catalog
that owns an entity's inferred search language with `GenerateSearch = true` on
its `SpecificationSet<T>` attribute. Other catalogs keep generating their
normal specification connectors. Generated fields include effective inherited
public readable members, while indexers, static members, and inaccessible
getters are omitted. Existing catalog members named `SearchRoot`, `RuleCatalog`,
`SearchRuleCatalog`, or `FieldCatalog` are diagnosed because those names are
reserved for generated support types. If a field name collides with an
inherited `object` member on the selector, use the explicit dynamic form
`.Sorted.By[Order.Fields.ToString]` or `.Then.By[Order.Fields.ToString]`.

## Deliberate non-goals

A specification is not a container for:

- sorting, paging, projection, joins, or includes;
- tracking, split-query, caching, or provider flags;
- mutations, commands, or async workflows;
- arbitrary validation UI state;
- a promise that every .NET expression translates everywhere; or
- a CRUD repository framework.

Those exclusions keep `a.Or.b` meaningful. Sorting and paging therefore live
in the separate immutable `Search<T>` description. Searches still exclude
projection, joins, includes, tracking, split-query settings, and provider
objects. The optional `IReadRepository<T>` contract standardizes only the small
materializing read surface already represented by specifications and searches.

## Current status

The repository targets .NET 10 and .NET 11 with C# 14. The coordinated 3.1.0 suite keeps the
starter dependency-free while making the repository contract, expression
translator, and EF Core implementation independently installable. The
checked-in specification and executable tests define its behavioral contract.
