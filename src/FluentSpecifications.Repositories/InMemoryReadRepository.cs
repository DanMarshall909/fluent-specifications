using System.Collections;
using System.Linq.Expressions;

namespace FluentSpecifications;

/// <summary>
/// Implements <see cref="IReadRepository{T}"/> over objects already in memory.
/// </summary>
/// <remarks>
/// <para>
/// This is not equivalent to a database. It applies no global query filters, so tenant or
/// soft-delete restrictions do not exist unless the source applies them. Rules and sorts run
/// with CLR semantics, including things a database would refuse or treat differently, such as
/// case-insensitive comparison. Nulls sort first in ascending order, and text sorts with the
/// invariant culture instead of a database collation. Results are the source instances, not copies.
/// </para>
/// <para>The repository is safe to share when the source is not being changed concurrently.</para>
/// </remarks>
/// <typeparam name="T">The candidate type queried by the repository.</typeparam>
public sealed class InMemoryReadRepository<T> : IReadRepository<T>
{
    private readonly Func<IEnumerable<T>> _source;

    /// <summary>
    /// Creates a repository over a copy of <paramref name="candidates"/>, taken now.
    /// </summary>
    public InMemoryReadRepository(IEnumerable<T> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var snapshot = candidates.ToArray();
        _source = () => snapshot;
    }

    /// <summary>
    /// Creates a repository that asks <paramref name="source"/> for the candidates once per operation.
    /// </summary>
    public InMemoryReadRepository(Func<IEnumerable<T>> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<T>> ListAsync(
        Spec<T> specification,
        CancellationToken cancellationToken = default) =>
        Run<IReadOnlyList<T>>(
            () => Matching(specification).ToArray(),
            cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<T>> ListAsync(
        Search<T> search,
        CancellationToken cancellationToken = default) =>
        Run<IReadOnlyList<T>>(
            () =>
            {
                ArgumentNullException.ThrowIfNull(search);
                var comparers = Comparers(search.Ordering);
                return Shape(Matching(search.Specification), search, comparers);
            },
            cancellationToken);

    /// <inheritdoc />
    public Task<Page<T>> PageAsync(
        PagedSearch<T> search,
        CancellationToken cancellationToken = default) =>
        Run(
            () =>
            {
                ArgumentNullException.ThrowIfNull(search);
                var comparers = Comparers(search.Ordering);
                var matches = Matching(search.Specification).ToArray();
                return new Page<T>(
                    Shape(matches, search, comparers),
                    search.Paging!.Number,
                    search.Paging.Size,
                    matches.Length);
            },
            cancellationToken);

    /// <inheritdoc />
    public Task<bool> AnyAsync(
        Spec<T> specification,
        CancellationToken cancellationToken = default) =>
        Run(() => Matching(specification).Any(), cancellationToken);

    /// <inheritdoc />
    public Task<bool> AnyAsync(
        Search<T> search,
        CancellationToken cancellationToken = default) =>
        Run(
            () =>
            {
                ArgumentNullException.ThrowIfNull(search);
                return Matching(search.Specification).Any();
            },
            cancellationToken);

    /// <inheritdoc />
    public Task<int> CountAsync(
        Spec<T> specification,
        CancellationToken cancellationToken = default) =>
        Run(() => Matching(specification).Count(), cancellationToken);

    /// <inheritdoc />
    public Task<int> CountAsync(
        Search<T> search,
        CancellationToken cancellationToken = default) =>
        Run(
            () =>
            {
                ArgumentNullException.ThrowIfNull(search);
                return Matching(search.Specification).Count();
            },
            cancellationToken);

    private static Task<TResult> Run<TResult>(
        Func<TResult> operation,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<TResult>(cancellationToken);
        }

        try
        {
            return Task.FromResult(operation());
        }
        catch (Exception exception)
        {
            return Task.FromException<TResult>(exception);
        }
    }

    private IEnumerable<T> Matching(Spec<T> specification)
    {
        ArgumentNullException.ThrowIfNull(specification);
        return _source().Where(specification.Matches);
    }

    private static T[] Shape(
        IEnumerable<T> matches,
        Search<T> search,
        IReadOnlyList<IComparer<object?>> comparers)
    {
        IOrderedEnumerable<T>? ordered = null;
        for (var index = 0; index < search.Ordering.Count; index++)
        {
            var sort = search.Ordering[index];
            var key = CompileKey(sort.Field);
            var comparer = comparers[index];
            ordered = (ordered, sort.Direction) switch
            {
                (null, SearchSortDirection.Ascending) => matches.OrderBy(key, comparer),
                (null, _) => matches.OrderByDescending(key, comparer),
                (_, SearchSortDirection.Ascending) => ordered.ThenBy(key, comparer),
                _ => ordered.ThenByDescending(key, comparer)
            };
        }

        var shaped = ordered ?? matches;
        if (search.Paging is not null)
        {
            shaped = shaped.Skip(search.Paging.Offset).Take(search.Paging.Size);
        }

        try
        {
            return shaped.ToArray();
        }
        catch (InvalidOperationException exception)
            when (exception.InnerException is IncomparableValuesException incomparable)
        {
            return Refuse<T[]>(
                search.Ordering[incomparable.SortIndex].Field,
                incomparable.SortIndex,
                incomparable.InnerException);
        }
    }

    private static Func<T, object?> CompileKey(SearchField<T> field)
    {
        var selector = field.Selector;
        return Expression.Lambda<Func<T, object?>>(
            Expression.Convert(selector.Body, typeof(object)),
            selector.Parameters).Compile();
    }

    // Built for every ordering before any candidate is read, so that an unsortable field
    // fails the same way whether there are no results, one result, or many.
    private static IComparer<object?>[] Comparers(IReadOnlyList<SearchSort<T>> ordering) =>
        ordering.Select((sort, index) =>
        {
            var type = Nullable.GetUnderlyingType(sort.Field.ValueType) ?? sort.Field.ValueType;

            // Text, and values whose real type is only known at run time.
            if (type == typeof(string) || type == typeof(object) || type.IsInterface)
            {
                return (IComparer<object?>)new SortComparer(Comparer.DefaultInvariant, index);
            }

            if (!typeof(IComparable).IsAssignableFrom(type) &&
                !typeof(IComparable<>).MakeGenericType(type).IsAssignableFrom(type))
            {
                return Refuse<IComparer<object?>>(sort.Field, index, null);
            }

            var comparer = (IComparer)typeof(Comparer<>)
                .MakeGenericType(sort.Field.ValueType)
                .GetProperty(nameof(Comparer<object>.Default))!
                .GetValue(null)!;
            return new SortComparer(comparer, index);
        }).ToArray();

    // Always throws SpecificationTranslationException.
    private static TResult Refuse<TResult>(
        SearchField<T> field,
        int index,
        Exception? cause) =>
        Preparation<TResult>.Failed(
        [
            new TranslationError(
                InMemoryRepositoryErrorCodes.SortFieldNotComparable,
                $"Sort field '{field.Name}' selects values of type '{field.ValueType.Name}' that cannot be compared.",
                $"$.sort[{index}]")
            {
                Exception = cause
            }
        ]).GetPlanOrThrow();

    private sealed class SortComparer(IComparer comparer, int sortIndex) : IComparer<object?>
    {
        public int Compare(object? x, object? y)
        {
            try
            {
                return comparer.Compare(x, y);
            }
            catch (ArgumentException exception)
            {
                throw new IncomparableValuesException(sortIndex, exception);
            }
        }
    }

    private sealed class IncomparableValuesException(int sortIndex, Exception inner) :
        Exception("Sort values cannot be compared.", inner)
    {
        public int SortIndex { get; } = sortIndex;
    }
}
