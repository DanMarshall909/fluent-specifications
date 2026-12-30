using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;

namespace FluentSpecifications.EntityFrameworkCore;

public sealed class RelationalSpecExecutor<T>
    where T : class
{
    private readonly QueryFilterPolicy _filters;
    private readonly ISpecTranslator<T, Expression<Func<T, bool>>> _translator;

    /// <summary>
    /// Creates an executor for a context. It refuses a model with global query filters unless the
    /// context has the query filter guard.
    /// </summary>
    public RelationalSpecExecutor(DbContext context)
        : this(context, QueryFilterPolicy.Default)
    {
    }

    /// <summary>
    /// Creates an executor and says what to do when the query filter guard is not registered.
    /// </summary>
    public RelationalSpecExecutor(DbContext context, MissingQueryFilterGuard whenGuardIsMissing)
    {
        _filters = new QueryFilterPolicy(context, whenGuardIsMissing);
        _translator = new RelationalSpecTranslator<T>(context, _filters);
    }

    public async Task<IReadOnlyList<T>> ListAsync(
        Spec<T> specification,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var query = Filter(specification);
        return await Execute(() => query.ToListAsync(cancellationToken)).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<T>> ListAsync(
        Search<T> search,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(search);

        var query = PrepareSearch(Filter(search.Specification), search);
        return await Execute(() => query.ToListAsync(cancellationToken)).ConfigureAwait(false);
    }

    public async Task<Page<T>> PageAsync(
        PagedSearch<T> search,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(search);

        var filteredQuery = Filter(search.Specification);
        var pageQuery = PrepareSearch(filteredQuery, search);
        var totalResults = await Execute(() => filteredQuery.CountAsync(cancellationToken))
            .ConfigureAwait(false);
        if (totalResults == 0)
        {
            return new Page<T>(
                [],
                search.Paging!.Number,
                search.Paging.Size,
                totalResults);
        }

        var results = await Execute(() => pageQuery.ToListAsync(cancellationToken))
            .ConfigureAwait(false);
        return new Page<T>(
            results,
            search.Paging!.Number,
            search.Paging.Size,
            totalResults);
    }

    public Task<bool> AnyAsync(
        Spec<T> specification,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var predicate = Prepare(specification);
        return Execute(() => _filters.Set<T>().AnyAsync(predicate, cancellationToken));
    }

    public Task<bool> AnyAsync(
        Search<T> search,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(search);
        var query = Filter(search.Specification);
        return Execute(() => query.AnyAsync(cancellationToken));
    }

    public Task<int> CountAsync(
        Spec<T> specification,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var predicate = Prepare(specification);
        return Execute(() => _filters.Set<T>().CountAsync(predicate, cancellationToken));
    }

    public Task<int> CountAsync(
        Search<T> search,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(search);
        var query = Filter(search.Specification);
        return Execute(() => query.CountAsync(cancellationToken));
    }

    // EF Core evaluates the rule again for each execution, so the guard can refuse here a query that
    // it accepted during preparation.
    private static async Task<TResult> Execute<TResult>(Func<Task<TResult>> run)
    {
        try
        {
            return await run().ConfigureAwait(false);
        }
        catch (QueryFilterBypassException bypass)
        {
            return Preparation<TResult>.Failed(
                [QueryFilterPolicy.Bypass("A rule or sort that changed after it was prepared", "$", cause: bypass)])
                .GetPlanOrThrow();
        }
    }

    private IQueryable<T> PrepareSearch(IQueryable<T> filtered, Search<T> search)
    {
        var ordering = InspectOrdering(search.Ordering);
        var ordered = ApplyOrdering(filtered, ordering);
        var shaped = search.Paging is not null
            ? ordered.Skip(search.Paging.Offset).Take(search.Paging.Size)
            : ordered;

        try
        {
            _ = shaped.ToQueryString();
            return shaped;
        }
        catch (Exception exception) when (TranslationFailure.Is(exception))
        {
            var errors = PreflightOrdering(filtered, ordering);
            if (errors.Count > 0)
            {
                return Preparation<IQueryable<T>>.Failed(errors).GetPlanOrThrow();
            }

            if (exception is QueryFilterBypassException bypass)
            {
                return Preparation<IQueryable<T>>.Failed(
                    [QueryFilterPolicy.Bypass("The search", "$", cause: bypass)]).GetPlanOrThrow();
            }

            return Preparation<IQueryable<T>>.Failed(
            [
                new TranslationError(
                    EntityFrameworkTranslationErrorCodes.SearchTranslationFailed,
                    "EF Core could not translate the complete search.",
                    "$")
                {
                    Exception = exception
                }
            ]).GetPlanOrThrow();
        }
    }

    private IReadOnlyList<Sort> InspectOrdering(IReadOnlyList<SearchSort<T>> ordering)
    {
        var errors = new List<TranslationError>();
        var sorts = new List<Sort>();
        for (var index = 0; index < ordering.Count; index++)
        {
            var field = ordering[index].Field;
            if (_filters.Inspect(field.Selector, Subject(field.Name), NodePath(index), null, out var selector)
                is { } error)
            {
                errors.Add(error);
            }

            sorts.Add(new Sort(field.Name, selector, ordering[index].Direction));
        }

        if (errors.Count > 0)
        {
            Preparation<IQueryable<T>>.Failed(errors).GetPlanOrThrow();
        }

        return sorts;
    }

    private IQueryable<T> Filter(Spec<T> specification)
    {
        var predicate = Prepare(specification);
        return _filters.Set<T>()
            .AsNoTracking()
            .Where(predicate);
    }

    private static IQueryable<T> ApplyOrdering(
        IQueryable<T> source,
        IReadOnlyList<Sort> ordering)
    {
        var query = source;
        for (var index = 0; index < ordering.Count; index++)
        {
            var item = ordering[index];
            var methodName = (index, item.Direction) switch
            {
                (0, SearchSortDirection.Ascending) => nameof(Queryable.OrderBy),
                (0, SearchSortDirection.Descending) => nameof(Queryable.OrderByDescending),
                (_, SearchSortDirection.Ascending) => nameof(Queryable.ThenBy),
                _ => nameof(Queryable.ThenByDescending)
            };
            var call = Expression.Call(
                typeof(Queryable),
                methodName,
                [typeof(T), item.Selector.ReturnType],
                query.Expression,
                Expression.Quote(item.Selector));
            query = query.Provider.CreateQuery<T>(call);
        }

        return query;
    }

    private static IReadOnlyList<TranslationError> PreflightOrdering(
        IQueryable<T> filtered,
        IReadOnlyList<Sort> ordering)
    {
        var errors = new List<TranslationError>();
        for (var index = 0; index < ordering.Count; index++)
        {
            try
            {
                _ = ApplyOrdering(filtered, [ordering[index]]).ToQueryString();
            }
            catch (QueryFilterBypassException bypass)
            {
                errors.Add(QueryFilterPolicy.Bypass(
                    Subject(ordering[index].Name),
                    NodePath(index),
                    cause: bypass));
            }
            catch (Exception exception) when (TranslationFailure.Is(exception))
            {
                errors.Add(new TranslationError(
                    EntityFrameworkTranslationErrorCodes.SortTranslationFailed,
                    $"EF Core could not translate sort field '{ordering[index].Name}'.{TranslationFailure.Detail(exception)}",
                    NodePath(index))
                {
                    Exception = exception
                });
            }
        }

        return errors;
    }

    private static string Subject(string field) => $"Sort field '{field}'";

    private static string NodePath(int sort) => $"$.sort[{sort}]";

    private Expression<Func<T, bool>> Prepare(Spec<T> specification)
    {
        ArgumentNullException.ThrowIfNull(specification);
        return _translator.Prepare(specification).GetPlanOrThrow();
    }

    /// <summary>A sort whose selector holds the captured values that were inspected.</summary>
    private sealed record Sort(string Name, LambdaExpression Selector, SearchSortDirection Direction);
}
