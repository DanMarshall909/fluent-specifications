---
title: Why specifications
description: Learn what the Specification Pattern is, the problem of duplicated business rules that it solves, and what Fluent Specifications removes from its usual cost.
order: 0
section: Start here
---

A specification is a business rule that has been made into an object. It answers
one question about a candidate: does this order, customer, or invoice satisfy
the rule?

## Where the pattern comes from

Eric Evans and Martin Fowler described the Specification Pattern, and it became
one of the building blocks of Domain-Driven Design. The idea is small. A rule
that is a value, rather than a condition buried in a method, can be named,
passed around, combined with other rules using *and*, *or*, and *not*, and asked
for more than a Boolean.

## The problem it solves

Most systems state the same rule in several places. Take "this order can ship".
A service checks that the order is paid, has a delivery address, and is not
suspended before it dispatches. A query selects the orders that are ready, and
leaves out the suspension check. An API response decides whether to show a
**Ship** button, and leaves out the address.

Nobody decided that those three should differ. The copies drifted, and nothing
in the build noticed. The result is a customer who sees a button for an order
that the back end then refuses.

The usual advice is to be careful. A specification removes the need: the rule
has one definition, and every use refers to it.

```csharp symbol="P:FluentSpecifications.Examples.OrderFulfilment.OrderRules.CanShip"
[Expose]
public static Spec<Order> CanShip =>
    Paid
        .And(HasDeliveryAddress)
        .And.Not(Suspended)
        .Named(
            "order.can-ship",
            "Can ship",
            "The order is not ready to ship.");
```

## What one definition buys

- **The check and the query share one definition.** The same rule evaluates an
  object in memory and filters rows in a database, so the two cannot drift apart
  the way copies do. A database can still compare nulls and text differently
  from .NET; the EF Core guide covers
  [null semantics](/docs/ef-core/#null-semantics-can-diverge) and
  [collations](/docs/ef-core/#strings-belong-to-the-database-collation).
- **The rule has a name the business recognizes.** `CanShip` reads the way a
  product owner says it. The conditions behind the name can change without a
  change at any call site.
- **Rules compose.** Small rules build larger ones, so a new policy is usually a
  new combination and not new logic.
- **A failure can be explained.** A rule that is an object can report which part
  did not pass, not only that something did not.
- **Rules are easy to test.** A rule needs no database, controller, or user
  interface around it.

Composition looks like this:

```csharp symbol="M:FluentSpecifications.Examples.OrderFulfilment.ShippingExamples.ReadyToShip"
public static Spec<Order> ReadyToShip() =>
    CanShip.And.HighPriority.And.Not.Suspended;
```

And an explanation is one call:

```csharp symbol="M:FluentSpecifications.Examples.OrderFulfilment.ShippingExamples.ExplainWhyShippingIsBlocked(FluentSpecifications.Examples.OrderFulfilment.Order)"
public static CheckResult ExplainWhyShippingIsBlocked(Order order) =>
    CanShip.Check(order);
```

## Why not just use EF Core?

Fluent Specifications does not replace EF Core. The EF Core package runs every
query through it. The question is where the rule lives.

With LINQ on a `DbSet`, a rule is a lambda inside a `Where`. That is a good way
to run a query and a poor home for a rule:

- **The lambda has no name.** The next query that needs the rule repeats the
  condition, and the two copies drift.
- **It filters rows but does not check an object.** Deciding whether one order
  can ship needs the condition again, written for memory.
- **It cannot explain itself.** A query returns rows or nothing. The reasons for
  a refusal have to be written by hand, in a third place.
- **`IQueryable` gives application code everything.** Any caller can add an
  include, a projection, or `IgnoreQueryFilters`, so tenant and soft-delete
  filters depend on every caller being careful.
- **A rule that cannot become SQL fails late.** EF Core throws when the query
  runs, with a message about an expression and not about a rule.

A specification answers each point. The rule has one name and one definition.
The same rule checks an object and filters rows. `Check` reports which named
rules failed. The repository accepts a rule or a search and returns materialized
results, and [refuses a rule that would switch off a global filter](/docs/ef-core/#global-filters-still-apply).
A rule that cannot be translated is reported by its ID before any command runs.

Projection, includes, tracking, and raw SQL stay in infrastructure, written
with EF Core as before.

## Why the pattern has a reputation for ceremony

Traditional implementations ask for a class per rule and expression plumbing in
each one. Many also let a specification carry sorting, paging, and includes, at
which point it is a query object, and repositories that return `IQueryable` let
the query logic leak into application code anyway.

Fluent Specifications keeps the benefits and removes that cost:

- a rule is one named value in a catalog, and a source generator supplies the
  fluent syntax;
- a specification stays Boolean, and a separate immutable search adds sorting
  and paging;
- repositories accept rules and return materialized answers, never `IQueryable`;
  and
- an unsupported rule is refused with a structured error before any command
  runs, instead of being filtered silently on the client.

## When you do not need it

A rule that is used once, in one place, and never queried is fine as an `if`
statement. Reach for a specification when a rule has a name in the business,
appears in more than one place, or must both check an object and select rows.

## Where to go next

[Getting started](/docs/getting-started/) installs the package and defines a
first catalog. The [prior-art notes](/docs/prior-art/) describe the libraries
that shaped this one. Dan's blog has the
[2.0 release announcement](https://blog.danmarshall.dev/articles/fluent-specifications-2-0/).
