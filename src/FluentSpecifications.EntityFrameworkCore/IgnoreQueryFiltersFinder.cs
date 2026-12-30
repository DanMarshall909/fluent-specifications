using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;

namespace FluentSpecifications.EntityFrameworkCore;

/// <summary>
/// Finds calls to any overload of <c>IgnoreQueryFilters</c>, the only operator with which a query
/// can switch off global query filters. It does not look inside captured values.
/// </summary>
internal class IgnoreQueryFiltersFinder : ExpressionVisitor
{
    public bool IgnoresQueryFilters { get; private set; }

    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        IgnoresQueryFilters |= node.Method.DeclaringType == typeof(EntityFrameworkQueryableExtensions) &&
            node.Method.Name == nameof(EntityFrameworkQueryableExtensions.IgnoreQueryFilters);
        return base.VisitMethodCall(node);
    }

    protected override Expression VisitExtension(Expression node) =>
        node.CanReduce ? Visit(node.ReduceAndCheck()) : base.VisitExtension(node);
}
