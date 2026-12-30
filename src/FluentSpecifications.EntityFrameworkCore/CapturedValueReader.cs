using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;

namespace FluentSpecifications.EntityFrameworkCore;

/// <summary>
/// Reads captured values: fields, properties, and array elements reached from a constant or a
/// static member, and <see cref="DbContext.Set{TEntity}()"/> on a captured context.
/// It runs no other method and no delegate, and it reads each member once.
/// </summary>
/// <param name="readsProperties">
/// Whether to read properties and context sets as well as fields. A field read runs no user code.
/// </param>
internal sealed class CapturedValueReader(bool readsProperties)
{
    private readonly Dictionary<MemberRead, Result?> _reads = [];

    /// <summary>
    /// Whether the expression has the shape of a captured value. This reads nothing.
    /// </summary>
    public static bool IsCaptured(Expression expression) => expression switch
    {
        ConstantExpression => true,
        MemberExpression member => member.Expression is null || IsCaptured(member.Expression),
        UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.TypeAs, Method: null } cast =>
            IsCaptured(cast.Operand),
        BinaryExpression { NodeType: ExpressionType.ArrayIndex } element =>
            IsCaptured(element.Left) && IsCaptured(element.Right),
        MethodCallExpression { Object: { } owner } call => IsContextSet(call.Method) &&
            IsCaptured(owner) &&
            call.Arguments.All(argument => argument is ConstantExpression),
        _ => false
    };

    /// <summary>Reads a captured value.</summary>
    /// <returns>
    /// <see langword="false"/> when the expression is not a captured value, or its getter was not
    /// run or threw, so that nothing is known about the value. A member of a null owner is read as
    /// null: EF Core cannot get a query from it either.
    /// </returns>
    public bool TryRead(Expression expression, out object? value)
    {
        value = null;
        if (!IsCaptured(expression))
        {
            return false;
        }

        var result = Read(expression);
        value = result?.Value;
        return result is not null;
    }

    // The expression is captured. The result is null when the value could not be read.
    private Result? Read(Expression expression) => expression switch
    {
        ConstantExpression constant => new Result(constant.Value),
        MemberExpression { Expression: null } member => ReadMember(null, member.Member),
        MemberExpression member => Read(member.Expression) is { } owner
            ? owner.Value is null ? Result.Nothing : ReadMember(owner.Value, member.Member)
            : null,
        UnaryExpression cast =>
            Read(cast.Operand) is { } operand && (operand.Value is null || cast.Type.IsInstanceOfType(operand.Value))
                ? operand
                : null,
        BinaryExpression element => ReadElement(element),
        MethodCallExpression call => readsProperties && Read(call.Object!) is { } context
            ? context.Value is null ? Result.Nothing : Try(() => ReadSet(context.Value, call))
            : null,
        _ => null
    };

    private static object? ReadSet(object context, MethodCallExpression call) => call.Method.Invoke(
        context,
        [.. call.Arguments.Select(argument => ((ConstantExpression)argument).Value)]);

    private Result? ReadMember(object? instance, MemberInfo member)
    {
        if (!readsProperties && member is not FieldInfo)
        {
            return null;
        }

        var key = new MemberRead(instance, member);
        if (!_reads.TryGetValue(key, out var result))
        {
            result = Try(() => member switch
            {
                FieldInfo field => field.GetValue(instance),
                PropertyInfo property => property.GetValue(instance),
                _ => null
            });
            _reads.Add(key, result);
        }

        return result;
    }

    private Result? ReadElement(BinaryExpression element) =>
        Read(element.Left) is { } array && Read(element.Right) is { } index
            ? Try(() => array.Value is Array items && index.Value is int position ? items.GetValue(position) : null)
            : null;

    private static bool IsContextSet(MethodInfo method) =>
        method.Name == nameof(DbContext.Set) && method.DeclaringType == typeof(DbContext);

    private static Result? Try(Func<object?> read)
    {
        try
        {
            return new Result(read());
        }
        catch (Exception)
        {
            return null;
        }
    }

    private sealed record Result(object? Value)
    {
        public static Result Nothing { get; } = new((object?)null);
    }

    // Compares owners by reference so that no user-defined equality runs.
    private readonly struct MemberRead(object? instance, MemberInfo member) : IEquatable<MemberRead>
    {
        private readonly object? _instance = instance;
        private readonly MemberInfo _member = member;

        public bool Equals(MemberRead other) =>
            ReferenceEquals(_instance, other._instance) && _member.Equals(other._member);

        public override bool Equals([NotNullWhen(true)] object? obj) => obj is MemberRead other && Equals(other);

        public override int GetHashCode() =>
            HashCode.Combine(RuntimeHelpers.GetHashCode(_instance), _member);
    }
}
