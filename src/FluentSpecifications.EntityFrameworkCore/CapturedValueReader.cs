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
internal sealed class CapturedValueReader
{
    private readonly Dictionary<Expression, Result> _values = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<MemberRead, Result> _reads = [];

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

    /// <summary>Reads a captured value, or gives the value that an earlier call read.</summary>
    /// <returns>
    /// <see langword="false"/> with a failure when reading threw, and without one when the
    /// expression is not a captured value.
    /// </returns>
    public bool TryRead(Expression expression, out object? value, out Exception? failure)
    {
        value = null;
        failure = null;
        if (!IsCaptured(expression))
        {
            return false;
        }

        (value, failure) = Read(expression);
        return failure is null;
    }

    // The expression is captured.
    private Result Read(Expression expression)
    {
        if (!_values.TryGetValue(expression, out var result))
        {
            result = ReadOnce(expression);
            _values.Add(expression, result);
        }

        return result;
    }

    private Result ReadOnce(Expression expression)
    {
        switch (expression)
        {
            case ConstantExpression constant:
                return new Result(constant.Value);

            case MemberExpression { Expression: null } member:
                return ReadMember(null, member.Member);

            case MemberExpression member:
                var owner = Read(member.Expression!);
                return owner.Failure is null ? ReadMember(owner.Value, member.Member) : owner;

            case UnaryExpression cast:
                var operand = Read(cast.Operand);
                return operand switch
                {
                    { Failure: not null } or { Value: null } => operand,
                    _ when cast.Type.IsInstanceOfType(operand.Value) => operand,
                    _ when cast.NodeType == ExpressionType.TypeAs => new Result(null),
                    _ => Try(cast.Type.Name, () => throw new InvalidCastException())
                };

            case BinaryExpression element:
                var array = Read(element.Left);
                var index = Read(element.Right);
                return array.Failure is not null ? array
                    : index.Failure is not null ? index
                    : Try("an array element", () => ((Array)array.Value!).GetValue(Convert.ToInt64(index.Value)));

            case MethodCallExpression call:
                var context = Read(call.Object!);
                return context.Failure is null ? Try(Name(call.Method), () => ReadSet(context.Value, call)) : context;

            default:
                throw new System.Diagnostics.UnreachableException();
        }
    }

    private static object? ReadSet(object? context, MethodCallExpression call) => call.Method.Invoke(
        context ?? throw new NullReferenceException(),
        [.. call.Arguments.Select(argument => ((ConstantExpression)argument).Value)]);

    private Result ReadMember(object? instance, MemberInfo member)
    {
        var key = new MemberRead(instance, member);
        if (!_reads.TryGetValue(key, out var result))
        {
            result = Try(Name(member), () => member switch
            {
                FieldInfo field when instance is not null || field.IsStatic => field.GetValue(instance),
                PropertyInfo property when instance is not null || property.GetMethod!.IsStatic =>
                    property.GetValue(instance),
                _ => throw new NullReferenceException()
            });
            _reads.Add(key, result);
        }

        return result;
    }

    private static bool IsContextSet(MethodInfo method) =>
        method.Name == nameof(DbContext.Set) && method.DeclaringType == typeof(DbContext);

    private static string Name(MemberInfo member) => $"{member.DeclaringType?.Name}.{member.Name}";

    private static Result Try(string source, Func<object?> read)
    {
        try
        {
            return new Result(read());
        }
        catch (Exception exception)
        {
            return new Result(
                null,
                new CapturedReadException(
                    source,
                    exception is TargetInvocationException { InnerException: { } inner } ? inner : exception));
        }
    }

    private sealed record Result(object? Value, Exception? Failure = null);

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
