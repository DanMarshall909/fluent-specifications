using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using static FluentSpecifications.EntityFrameworkCore.Tests.TenantDatabase;

namespace FluentSpecifications.EntityFrameworkCore.Tests;

/// <summary>Rules that applications write. Each matches exactly the tenant's own account.</summary>
internal static class RealisticRules
{
    /// <summary>Rules that inspection accepts, so they run with or without the guard.</summary>
    public static readonly string[] Inspectable =
    [
        "id list",
        "id set",
        "strongly typed ids",
        "strongly typed id",
        "enum list",
        "nullable",
        "nullable list",
        "string members",
        "math",
        "date members",
        "Like",
        "navigation",
        "navigation with captured ids",
        "correlated DbSet property",
        "correlated Set",
        "ids from a subquery",
        "FromSql",
        "captured query",
        "captured predicate",
        "array from a helper",
        "materialized subquery"
    ];

    /// <summary>Rules that get a query, sequence, or predicate from a call, which only EF Core can evaluate.</summary>
    public static readonly string[] NeedGuard =
    [
        "list from a helper",
        "read-only list from a helper",
        "query extension method",
        "predicate from a helper",
        "predicate from a helper over a navigation",
        "lookup",
        "shared set by name",
        "member of a list element",
        "query from a delegate"
    ];

    public static Expression<Func<Account, bool>> Rule(string name, TenantDbContext context)
    {
        var ids = new List<int> { OwnAccountId, OtherAccountId };
        var idSet = ids.ToHashSet();
        var customers = new List<CustomerId> { OwnCustomer };
        var customer = OwnCustomer;
        var kinds = new[] { AccountKind.Premium };
        int? limit = 10;
        var limits = new List<int?> { 10, null };
        var prefix = "ow";
        var pattern = "o%";
        var today = Opened.AddDays(1);
        var invoices = context.Invoices.Where(invoice => invoice.Id > 0);
        var predicate = IsNumbered();
        var lookup = ids.ToLookup(_ => TenantFilter);
        var sources = new List<InvoiceSource> { new() { Query = invoices } };
        var setName = context.Model.FindEntityType(typeof(Invoice))!.Name;
        Func<IQueryable<Invoice>> factory = () => context.Invoices;

        return name switch
        {
            "id list" => account => ids.Contains(account.Id),
            "id set" => account => idSet.Contains(account.Id),
            "strongly typed ids" => account => customers.Contains(account.CustomerId),
            "strongly typed id" => account => account.CustomerId == customer,
            "enum list" => account => kinds.Contains(account.Kind),
            "nullable" => account => account.CreditLimit == limit && account.CreditLimit.HasValue,
            "nullable list" => account => limits.Contains(account.CreditLimit),
            "string members" => account =>
                account.Name.StartsWith(prefix) && account.Name.Length == 3 && account.Name.ToUpper() == "OWN",
            "math" => account => Math.Abs(account.Id - 2) == 1,
            "date members" => account => account.OpenedAt < today && account.OpenedAt.Year == 2020,
            "Like" => account => EF.Functions.Like(account.Name, pattern),
            "navigation" => account => account.Invoices.Any(invoice => invoice.Id > 0),
            "navigation with captured ids" =>
                account => account.Invoices.Any(invoice => ids.Contains(invoice.Id)),
            "correlated DbSet property" =>
                account => context.Invoices.Any(invoice => invoice.AccountId == account.Id),
            "correlated Set" =>
                account => context.Set<Invoice>().Any(invoice => invoice.AccountId == account.Id),
            "ids from a subquery" =>
                account => context.Invoices.Select(invoice => invoice.AccountId).Contains(account.Id),
            "FromSql" => account => context.Invoices
                .FromSql($"""SELECT * FROM "Invoices" WHERE "Id" = {1}""")
                .Any(invoice => invoice.AccountId == account.Id),
            "captured query" => account => invoices.Any(invoice => invoice.AccountId == account.Id),
            "captured predicate" => account =>
                account.Invoices.AsQueryable().Any(predicate) && context.Invoices.Any(predicate),
            "array from a helper" => account => IdArray().Contains(account.Id),
            "materialized subquery" => account =>
                context.Invoices.Select(invoice => invoice.AccountId).ToList().Contains(account.Id),
            "list from a helper" => account => IdList().Contains(account.Id),
            "read-only list from a helper" => account => ReadOnlyIds().Contains(account.Id),
            "query extension method" => account => context.Invoices.Numbered()
                .Any(invoice => invoice.AccountId == account.Id),
            "predicate from a helper" => account => context.Invoices.Where(IsNumbered())
                .Any(invoice => invoice.AccountId == account.Id),
            "predicate from a helper over a navigation" =>
                account => account.Invoices.AsQueryable().Any(IsNumbered()),
            "lookup" => account => lookup[TenantFilter].Contains(account.Id),
            "shared set by name" => account => context.Set<Invoice>(setName)
                .Any(invoice => invoice.AccountId == account.Id),
            "member of a list element" =>
                account => sources[0].Query.Any(invoice => invoice.AccountId == account.Id),
            "query from a delegate" => account => factory()
                .Any(invoice => invoice.AccountId == account.Id),
            _ => throw new ArgumentOutOfRangeException(nameof(name))
        };
    }

    /// <summary>The same rules, with the call made before the rule is defined.</summary>
    public static Expression<Func<Account, bool>> Rewritten(string name, TenantDbContext context)
    {
        var list = IdList();
        var readOnly = ReadOnlyIds();
        var numbered = context.Invoices.Numbered();
        var predicate = IsNumbered();
        var group = list.ToLookup(_ => TenantFilter)[TenantFilter].ToList();
        var query = new List<InvoiceSource> { new() { Query = context.Invoices } }[0].Query;
        Func<IQueryable<Invoice>> factory = () => context.Invoices;
        var produced = factory();
        IQueryable<Invoice> set = context.Set<Invoice>();

        return name switch
        {
            "list from a helper" => account => list.Contains(account.Id),
            "read-only list from a helper" => account => readOnly.Contains(account.Id),
            "query extension method" =>
                account => numbered.Any(invoice => invoice.AccountId == account.Id),
            "predicate from a helper" => account => context.Invoices.Where(predicate)
                .Any(invoice => invoice.AccountId == account.Id),
            "predicate from a helper over a navigation" =>
                account => account.Invoices.AsQueryable().Any(predicate),
            "lookup" => account => group.Contains(account.Id),
            "shared set by name" => account => set.Any(invoice => invoice.AccountId == account.Id),
            "member of a list element" =>
                account => query.Any(invoice => invoice.AccountId == account.Id),
            "query from a delegate" =>
                account => produced.Any(invoice => invoice.AccountId == account.Id),
            _ => throw new ArgumentOutOfRangeException(nameof(name))
        };
    }

    private static IQueryable<Invoice> Numbered(this IQueryable<Invoice> invoices) =>
        invoices.Where(invoice => invoice.Id > 0);

    private static Expression<Func<Invoice, bool>> IsNumbered() => invoice => invoice.Id > 0;

    private static int[] IdArray() => [OwnAccountId, OtherAccountId];

    private static List<int> IdList() => [OwnAccountId, OtherAccountId];

    private static IReadOnlyList<int> ReadOnlyIds() => IdList();

    private sealed class InvoiceSource
    {
        public required IQueryable<Invoice> Query { get; init; }
    }
}
