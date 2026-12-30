using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace FluentSpecifications.EntityFrameworkCore;

/// <summary>
/// Holds a captured value that was read once, in place of the variable or property it came from.
/// </summary>
/// <remarks>
/// EF Core treats a member of a constant object as a captured variable. It inlines a query found
/// there and sends anything else as a parameter, so pinned values do not become SQL literals and
/// do not add entries to the query cache.
/// </remarks>
internal static class PinnedValue
{
    /// <summary>An expression that always gives the same value.</summary>
    /// <param name="replaced">The expression that this replaces.</param>
    /// <param name="value">The value that EF Core gets.</param>
    /// <param name="source">The value that was read. Pins of the same source count as equal.</param>
    /// <param name="failure">What reading threw. EF Core gets this exception if it uses the value.</param>
    public static Expression For(Expression replaced, object? value, object? source, Exception? failure)
    {
        var type = typeof(PinnedValue<>).MakeGenericType(replaced.Type);
        return Expression.Property(
            Expression.Constant(Activator.CreateInstance(type, value, source, failure)),
            new NamedProperty(type.GetProperty(nameof(PinnedValue<>.Value))!, Name(replaced)));
    }

    // The name that EF Core gives the parameter for a chain of captured members.
    private static string Name(Expression expression) => expression switch
    {
        MemberExpression { Expression: { } owner and not ConstantExpression } member =>
            $"{Name(owner)}_{SourceName(member.Member.Name)}",
        MemberExpression member => SourceName(member.Member.Name),
        UnaryExpression cast => Name(cast.Operand),
        _ => nameof(PinnedValue<>.Value)
    };

    // The compiler writes the name from the source between angle brackets, if there is one.
    private static string SourceName(string name)
    {
        var start = name.IndexOf('<');
        var end = name.IndexOf('>');
        return end < 0 ? name : start >= 0 && end > start + 1 ? name[(start + 1)..end] : name[(end + 1)..];
    }

    /// <summary>
    /// A property under another name. EF Core names a parameter after the member it comes from, so
    /// this usually keeps the parameter name that EF Core would give it.
    /// </summary>
    private sealed class NamedProperty(PropertyInfo property, string name) : PropertyInfo
    {
        private readonly PropertyInfo _property = property;

        public override string Name => name;

        public override PropertyAttributes Attributes => _property.Attributes;

        public override bool CanRead => true;

        public override bool CanWrite => false;

        public override Type PropertyType => _property.PropertyType;

        public override Type? DeclaringType => _property.DeclaringType;

        public override Type? ReflectedType => _property.ReflectedType;

        public override MethodInfo[] GetAccessors(bool nonPublic) => _property.GetAccessors(nonPublic);

        public override MethodInfo? GetGetMethod(bool nonPublic) => _property.GetGetMethod(nonPublic);

        public override MethodInfo? GetSetMethod(bool nonPublic) => null;

        public override ParameterInfo[] GetIndexParameters() => [];

        public override object? GetValue(
            object? obj,
            BindingFlags invokeAttr,
            Binder? binder,
            object?[]? index,
            CultureInfo? culture) => _property.GetValue(obj, invokeAttr, binder, index, culture);

        public override void SetValue(
            object? obj,
            object? value,
            BindingFlags invokeAttr,
            Binder? binder,
            object?[]? index,
            CultureInfo? culture) => throw new NotSupportedException();

        public override object[] GetCustomAttributes(bool inherit) => _property.GetCustomAttributes(inherit);

        public override object[] GetCustomAttributes(Type attributeType, bool inherit) =>
            _property.GetCustomAttributes(attributeType, inherit);

        public override bool IsDefined(Type attributeType, bool inherit) =>
            _property.IsDefined(attributeType, inherit);

        public override bool Equals(object? obj) =>
            obj is NamedProperty other && _property.Equals(other._property) && Name == other.Name;

        public override int GetHashCode() => HashCode.Combine(_property, Name);
    }
}

/// <inheritdoc cref="PinnedValue"/>
internal sealed class PinnedValue<T>(object? value, object? source, Exception? failure)
{
    private readonly object? _source = failure ?? source;

    public T? Value => failure is null ? (T?)value : throw failure;

    // EF Core sends equal expressions as one parameter, as it does for one variable used twice.
    public override bool Equals(object? obj) =>
        obj is PinnedValue<T> other && ReferenceEquals(_source, other._source);

    public override int GetHashCode() => RuntimeHelpers.GetHashCode(_source);
}
