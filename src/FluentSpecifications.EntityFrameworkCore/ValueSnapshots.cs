using System.Collections;
using System.Linq.Expressions;

namespace FluentSpecifications.EntityFrameworkCore;

/// <summary>
/// Reads what captured queries, expressions, and collections contain, once each, so that what is
/// inspected and what is pinned are the same.
/// </summary>
internal sealed class ValueSnapshots
{
    private readonly Dictionary<object, Query?> _queries = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<object, Expression> _reduced = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<object, IReadOnlyList<object?>?> _elements = new(ReferenceEqualityComparer.Instance);

    /// <summary>What a query consists of, or null when reading it threw.</summary>
    public Query? Read(IQueryable query) => Once(_queries, query, () =>
    {
        var expression = query.Expression;
        return new Query(expression, Reduce(expression), query.Provider);
    });

    /// <summary>
    /// The elements of a collection, or null when there are more than <paramref name="most"/> or
    /// enumerating threw. A dictionary gives its keys and then its values.
    /// </summary>
    public IReadOnlyList<object?>? Elements(IEnumerable sequence, int most) => Once(_elements, sequence, () =>
    {
        if (sequence is IDictionary dictionary)
        {
            var entries = new List<DictionaryEntry>();
            var enumerator = dictionary.GetEnumerator();
            while (entries.Count <= most && enumerator.MoveNext())
            {
                entries.Add(enumerator.Entry);
            }

            return entries.Count > most
                ? null
                : [.. entries.Select(entry => entry.Key), .. entries.Select(entry => entry.Value)];
        }

        var elements = sequence.Cast<object?>().Take(most + 1).ToArray();
        return elements.Length > most ? null : elements;
    });

    /// <summary>
    /// Replaces custom nodes with what they reduce to, because a node could reduce to something else
    /// the next time.
    /// </summary>
    public Expression Reduce(Expression expression)
    {
        if (!_reduced.TryGetValue(expression, out var reduced))
        {
            reduced = new Reducer().Visit(expression);
            _reduced[expression] = reduced;
            _reduced[reduced] = reduced;
        }

        return reduced;
    }

    private static TResult? Once<TResult>(Dictionary<object, TResult?> results, object key, Func<TResult?> read)
        where TResult : class
    {
        if (!results.TryGetValue(key, out var result))
        {
            try
            {
                result = read();
            }
            catch (Exception)
            {
                result = null;
            }

            results[key] = result;
        }

        return result;
    }

    /// <param name="Original">The expression as the query gave it.</param>
    /// <param name="Expression">The same expression without custom nodes.</param>
    /// <param name="Provider">The provider of the query.</param>
    internal sealed record Query(Expression Original, Expression Expression, IQueryProvider Provider);

    private sealed class Reducer : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node) =>
            node.CanReduce ? Visit(node.ReduceAndCheck()) : base.VisitExtension(node);
    }
}
