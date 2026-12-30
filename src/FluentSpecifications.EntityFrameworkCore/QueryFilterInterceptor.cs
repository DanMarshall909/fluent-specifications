using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace FluentSpecifications.EntityFrameworkCore;

/// <summary>
/// Refuses to let EF Core compile a marked query that ignores global query filters.
/// </summary>
/// <remarks>
/// <para>
/// EF Core calls this with the tree it is about to compile, after it has evaluated captured values
/// and replaced captured queries with their expressions. Nothing in the rule is evaluated again
/// after that, so what is checked here is what runs.
/// </para>
/// <para>
/// EF Core calls it only when it compiles a query, not when it finds a compiled one in its cache.
/// The mark is part of the cache key, so a marked query never reuses a plan compiled for another
/// query, and every cached plan for a marked query has passed this check.
/// </para>
/// <para>
/// The mark is a call that EF Core cannot translate and that only this class removes. If the check
/// does not run, the query fails instead of running unchecked.
/// </para>
/// </remarks>
internal sealed class QueryFilterInterceptor : IQueryExpressionInterceptor
{
    private static readonly MethodInfo MarkMethod =
        new Func<IQueryable<object>, IQueryable<object>>(Marked).Method.GetGenericMethodDefinition();

    private QueryFilterInterceptor()
    {
    }

    // EF Core builds a separate internal service provider for each instance, so there is only one.
    public static QueryFilterInterceptor Instance { get; } = new();

    public static bool IsRegistered(IDbContextOptions options) =>
        options.FindExtension<CoreOptionsExtension>()?.Interceptors?.Contains(Instance) == true;

    /// <summary>Marks a query so that it cannot be compiled without being checked.</summary>
    public static IQueryable<T> Mark<T>(IQueryable<T> query) => query.Provider.CreateQuery<T>(
        Expression.Call(MarkMethod.MakeGenericMethod(typeof(T)), query.Expression));

    public Expression QueryCompilationStarting(
        Expression queryExpression,
        QueryExpressionEventData eventData)
    {
        var check = new Check();
        var query = check.Visit(queryExpression);
        if (!check.IsMarked)
        {
            return queryExpression;
        }

        return check.IgnoresQueryFilters ? throw new QueryFilterBypassException() : query;
    }

    private static IQueryable<T> Marked<T>(IQueryable<T> query) =>
        throw new InvalidOperationException("A marked query is only ever translated.");

    /// <summary>Removes the mark, and reduces custom nodes so that EF Core gets the checked tree.</summary>
    private sealed class Check : IgnoreQueryFiltersFinder
    {
        public bool IsMarked { get; private set; }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (!node.Method.IsGenericMethod || node.Method.GetGenericMethodDefinition() != MarkMethod)
            {
                return base.VisitMethodCall(node);
            }

            IsMarked = true;
            return Visit(node.Arguments[0]);
        }
    }
}
