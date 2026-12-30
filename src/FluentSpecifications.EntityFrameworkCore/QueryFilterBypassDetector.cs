using System.Collections;
using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;

namespace FluentSpecifications.EntityFrameworkCore;

/// <summary>
/// Finds <c>IgnoreQueryFilters</c> anywhere an expression can bring it into a query.
/// One such call removes global query filters from the whole query, including the outer one.
/// </summary>
/// <remarks>
/// EF Core inlines captured queries, so the captured values have to be read and searched
/// as well as the expression that was written.
/// </remarks>
internal sealed class QueryFilterBypassDetector : ExpressionVisitor
{
    private readonly HashSet<object> _inspected = new(ReferenceEqualityComparer.Instance);
    private bool _found;

    public static bool IgnoresQueryFilters(Expression expression)
    {
        var detector = new QueryFilterBypassDetector();
        detector.Visit(expression);
        return detector._found;
    }

    public override Expression? Visit(Expression? node)
    {
        if (node is null || _found)
        {
            return node;
        }

        InspectCapturedValue(node);
        return _found ? node : base.Visit(node);
    }

    protected override Expression VisitMethodCall(MethodCallExpression node)
    {
        if (node.Method.DeclaringType == typeof(EntityFrameworkQueryableExtensions) &&
            node.Method.Name == nameof(EntityFrameworkQueryableExtensions.IgnoreQueryFilters))
        {
            _found = true;
            return node;
        }

        return base.VisitMethodCall(node);
    }

    private void InspectCapturedValue(Expression node)
    {
        if (node is LambdaExpression ||
            node.NodeType is ExpressionType.Quote or ExpressionType.Extension ||
            !MayHoldQuery(node.Type) ||
            !IsIndependentOfParameters(node))
        {
            return;
        }

        object? value;
        try
        {
            value = Expression.Lambda<Func<object?>>(Expression.Convert(node, typeof(object)))
                .Compile(preferInterpretation: true)();
        }
        catch (Exception)
        {
            // EF Core evaluates this same expression to build the query, so a value that
            // cannot be read here cannot reach the database either.
            return;
        }

        var captured = value switch
        {
            IQueryable query => query.Expression,
            Expression expression => expression,
            _ => null
        };
        if (captured is not null && _inspected.Add(value!))
        {
            Visit(captured);
        }
    }

    // Narrow on purpose: evaluating a concrete result type such as List<T> would run a query.
    private static bool MayHoldQuery(Type type) =>
        type == typeof(object) ||
        typeof(IQueryable).IsAssignableFrom(type) ||
        typeof(Expression).IsAssignableFrom(type) ||
        (type.IsInterface && typeof(IEnumerable).IsAssignableFrom(type));

    private static bool IsIndependentOfParameters(Expression node)
    {
        var finder = new FreeParameterFinder();
        finder.Visit(node);
        return !finder.Found;
    }

    private sealed class FreeParameterFinder : ExpressionVisitor
    {
        private readonly HashSet<ParameterExpression> _declared = [];

        public bool Found { get; private set; }

        protected override Expression VisitLambda<TDelegate>(Expression<TDelegate> node)
        {
            _declared.UnionWith(node.Parameters);
            return base.VisitLambda(node);
        }

        protected override Expression VisitParameter(ParameterExpression node)
        {
            Found |= !_declared.Contains(node);
            return node;
        }
    }
}
