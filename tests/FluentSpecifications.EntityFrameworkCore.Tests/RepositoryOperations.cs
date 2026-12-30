using System.Linq.Expressions;
using static FluentSpecifications.EntityFrameworkCore.Tests.TenantDatabase;

namespace FluentSpecifications.EntityFrameworkCore.Tests;

/// <summary>What one operation did: it was refused with a code, or it reached these accounts.</summary>
internal sealed record OperationResult(string Operation, string? Code, int[] AccountIds, string[] Sql)
{
    public int Commands => Sql.Length;

    public bool IsRefused => Code is not null;
}

/// <summary>Runs a predicate through every repository operation, as a filter and as a sort.</summary>
internal static class RepositoryOperations
{
    public const string RuleId = "account.rule";

    private static readonly SearchField<Account> Id =
        SearchField.Define<Account, int>("Id", account => account.Id);

    private static readonly Spec<Account> IsOther =
        Spec.Define<Account>("account.other", "Other", account => account.Id == OtherAccountId);

    private static readonly Dictionary<
        string,
        Func<IReadRepository<Account>, Expression<Func<Account, bool>>, Task<int[]>>> All = new()
        {
            ["ListAsync(rule)"] = async (accounts, predicate) =>
                Ids(await accounts.ListAsync(Rule(predicate))),
            ["ListAsync(search)"] = async (accounts, predicate) =>
                Ids(await accounts.ListAsync(Matching(predicate))),
            ["PageAsync"] = async (accounts, predicate) =>
            {
                var page = await accounts.PageAsync(Matching(predicate).Page(1).OfSize(10));
                return [.. Ids(page.Results).Union(FromCount(page.TotalResults))];
            },
            ["AnyAsync(rule)"] = async (accounts, predicate) =>
                await accounts.AnyAsync(Rule(predicate)) ? [OwnAccountId] : [],
            ["AnyAsync(rule for another tenant)"] = async (accounts, predicate) =>
                await accounts.AnyAsync(Rule(predicate).And(IsOther)) ? [OtherAccountId] : [OwnAccountId],
            ["AnyAsync(search for another tenant)"] = async (accounts, predicate) =>
                await accounts.AnyAsync(Search.Matching(Rule(predicate).And(IsOther)))
                    ? [OtherAccountId]
                    : [OwnAccountId],
            ["CountAsync(rule)"] = async (accounts, predicate) =>
                FromCount(await accounts.CountAsync(Rule(predicate))),
            ["CountAsync(search)"] = async (accounts, predicate) =>
                FromCount(await accounts.CountAsync(Matching(predicate))),
            ["ListAsync(sort)"] = async (accounts, predicate) =>
                Ids(await accounts.ListAsync(SortedBy(predicate))),
            ["PageAsync(sort)"] = async (accounts, predicate) =>
            {
                var page = await accounts.PageAsync(SortedBy(predicate).Page(1).OfSize(10));
                return [.. Ids(page.Results).Union(FromCount(page.TotalResults))];
            }
        };

    /// <param name="database">The database to query.</param>
    /// <param name="repository">The repository under test.</param>
    /// <param name="predicate">Creates the predicate, so that each operation starts with a fresh one.</param>
    public static async Task<IReadOnlyList<OperationResult>> RunAsync(
        TenantDatabase database,
        IReadRepository<Account> repository,
        Func<Expression<Func<Account, bool>>> predicate)
    {
        var results = new List<OperationResult>();
        foreach (var (name, run) in All)
        {
            var fresh = predicate();
            database.Commands.Reset();
            string? code = null;
            int[] ids = [];
            try
            {
                ids = await run(repository, fresh);
            }
            catch (SpecificationTranslationException refused)
            {
                code = refused.Errors[0].Code;
            }

            results.Add(new OperationResult(name, code, ids, [.. database.Commands.Executed]));
        }

        return results;
    }

    private static Spec<Account> Rule(Expression<Func<Account, bool>> predicate) =>
        Spec.Define(RuleId, "Rule", predicate);

    private static OrderedSearch<Account> Matching(Expression<Func<Account, bool>> predicate) =>
        Search.Matching(Rule(predicate)).Sorted.By[Id].Asc;

    private static OrderedSearch<Account> SortedBy(Expression<Func<Account, bool>> predicate) =>
        Search.All<Account>()
            .Sorted.By[SearchField.Define(
                "Rule",
                Expression.Lambda<Func<Account, int>>(
                    Expression.Condition(predicate.Body, Expression.Constant(0), Expression.Constant(1)),
                    predicate.Parameters))].Asc
            .Then.By[Id].Asc;

    private static int[] Ids(IEnumerable<Account> accounts) => [.. accounts.Select(account => account.Id)];

    // The accounts are numbered from one, and the tenant's own comes first.
    private static int[] FromCount(int count) => [.. Enumerable.Range(OwnAccountId, count)];
}
