using System.Collections;
using System.Linq.Expressions;
using System.Reflection;

namespace FluentSpecifications.EntityFrameworkCore;

/// <summary>
/// Replaces each captured value that could hold a query with the value that was inspected, so that
/// EF Core does not read the variable or property again and cannot find something else there.
/// </summary>
/// <remarks>
/// Values whose type cannot hold a query are left for EF Core to read. So are methods and delegates,
/// whose results cannot be known without running them.
/// </remarks>
internal sealed class CapturedValuePinner(
    QuerySourceInspector inspector,
    CapturedValueReader reader,
    ValueSnapshots snapshots) : ExpressionVisitor
{
    private readonly Dictionary<object, object> _pinned = new(ReferenceEqualityComparer.Instance);

    public override Expression? Visit(Expression? node)
    {
        if (node is null or ConstantExpression || !CapturedValueReader.IsCaptured(node))
        {
            return base.Visit(node);
        }

        if (!QueryCarrier.CanCarryQuery(node.Type) || IsPlain(node))
        {
            return node;
        }

        if (!reader.TryRead(node, out var value, out var failure))
        {
            return PinnedValue.For(node, null, null, failure);
        }

        var pinned = Pin(value);
        if (ReferenceEquals(pinned, value) && IsConstant(node))
        {
            return node;
        }

        if (pinned is null || node.Type.IsInstanceOfType(pinned))
        {
            return PinnedValue.For(node, pinned, value, failure: null);
        }

        // The declared type is more specific than IQueryable, so put the query's expression here.
        if (pinned is IQueryable { Expression: var expression } && node.Type.IsAssignableFrom(expression.Type))
        {
            return expression;
        }

        inspector.Reject(node);
        return PinnedValue.For(node, value, value, failure: null);
    }

    protected override Expression VisitConstant(ConstantExpression node)
    {
        var pinned = Pin(node.Value);
        if (ReferenceEquals(pinned, node.Value))
        {
            return node;
        }

        if (node.Type.IsInstanceOfType(pinned))
        {
            return Expression.Constant(pinned, node.Type);
        }

        inspector.Reject(node);
        return node;
    }

    private object? Pin(object? value)
    {
        if (value is null || !QueryCarrier.CanCarryQuery(value.GetType()))
        {
            return value;
        }

        if (_pinned.TryGetValue(value, out var known))
        {
            return known;
        }

        // The entry is there before the contents are pinned, so that cycles end.
        _pinned[value] = value;
        if (!inspector.IsChecked(value))
        {
            if (value is IQueryable or Expression)
            {
                inspector.Reject(Expression.Constant(value));
            }

            return value;
        }

        return _pinned[value] = value switch
        {
            IQueryable query => PinQuery(query),
            Expression expression => Visit(snapshots.Reduce(expression))!,
            IEnumerable sequence when QueryCarrier.ElementsCanCarryQuery(value.GetType()) =>
                PinElements(sequence),
            _ => value
        };
    }

    private object PinQuery(IQueryable query)
    {
        var snapshot = snapshots.Read(query)!;
        var expression = Visit(snapshot.Expression)!;

        // The queries of EF Core and of the framework never change their expression.
        return expression == snapshot.Original && QuerySourceInspector.IsPlatformType(query.GetType())
            ? query
            : Activator.CreateInstance(
                typeof(PinnedQuery<>).MakeGenericType(QueryCarrier.ElementType(expression.Type) ?? typeof(object)),
                expression,
                snapshot.Provider)!;
    }

    private object PinElements(IEnumerable sequence)
    {
        var elements = inspector.Elements(sequence)!;
        var pinned = elements.Select(Pin).ToArray();
        if (CollectionCopy.Of(sequence, elements, pinned) is { } copy)
        {
            return copy;
        }

        inspector.Reject(Expression.Constant(sequence));
        return sequence;
    }

    // The type before a cast can say more than the type after it. EF Core must see such a value, because
    // it could be one that the database supplies, such as DateTime.UtcNow.
    private static bool IsPlain(Expression node) =>
        node is UnaryExpression cast
            ? IsPlain(cast.Operand)
            : (node.Type.IsValueType || node.Type.IsSealed) && !QueryCarrier.CanCarryQuery(node.Type);

    // EF Core sends a static readonly field as a constant, and it cannot change anyway.
    private static bool IsConstant(Expression node) =>
        node is MemberExpression { Expression: null, Member: FieldInfo { IsInitOnly: true } };
}
