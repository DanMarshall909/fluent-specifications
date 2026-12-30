using System.Collections;
using System.Linq.Expressions;

namespace FluentSpecifications.EntityFrameworkCore;

/// <summary>A query whose expression cannot change after it was inspected.</summary>
internal sealed class PinnedQuery<T>(Expression expression, IQueryProvider provider) : IOrderedQueryable<T>
{
    public Type ElementType => typeof(T);

    public Expression Expression => expression;

    public IQueryProvider Provider => provider;

    public IEnumerator<T> GetEnumerator() => provider.Execute<IEnumerable<T>>(expression).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
