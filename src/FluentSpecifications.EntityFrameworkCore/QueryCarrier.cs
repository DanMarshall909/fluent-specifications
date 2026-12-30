using System.Collections;
using System.Linq.Expressions;

namespace FluentSpecifications.EntityFrameworkCore;

/// <summary>
/// Decides from a declared type whether a value could be, or could contain, a query.
/// EF Core looks at the value and not at its declared type, so any type that a query class
/// could derive from or implement counts, provided an operator could then read it as a sequence.
/// </summary>
internal static class QueryCarrier
{
    /// <summary>
    /// The value itself could be used as a query: a sequence, an interface, <see cref="object"/>,
    /// or an expression. Sealed types, value types, and arrays cannot, unless they are queries.
    /// </summary>
    public static bool CanBeQuery(Type type) =>
        IsQuery(type) ||
        (type is { IsValueType: false, IsArray: false, IsSealed: false } &&
            (type == typeof(object) ||
                type.IsInterface ||
                typeof(IEnumerable).IsAssignableFrom(type)));

    /// <summary>A query could be this value, one of its elements, or what it returns.</summary>
    public static bool CanCarryQuery(Type type) => CanCarryQuery(type, []);

    /// <summary>The declared type says that the value is a query or an expression.</summary>
    public static bool IsQuery(Type type) =>
        typeof(IQueryable).IsAssignableFrom(type) || typeof(Expression).IsAssignableFrom(type);

    /// <summary>The elements of a value of this type could carry a query.</summary>
    public static bool ElementsCanCarryQuery(Type type) =>
        type.IsArray
            ? CanCarryQuery(type.GetElementType()!)
            : ElementTypes(type) is { Length: > 0 } elements
                ? elements.Any(CanCarryQuery)
                : typeof(IEnumerable).IsAssignableFrom(type);

    /// <summary>The type of the elements of a sequence, if the type gives one.</summary>
    public static Type? ElementType(Type type) => ElementTypes(type).FirstOrDefault();

    private static bool CanCarryQuery(Type type, HashSet<Type> visited)
    {
        if (!visited.Add(type))
        {
            return false;
        }

        if (CanBeQuery(type))
        {
            return true;
        }

        if (type.IsArray)
        {
            return CanCarryQuery(type.GetElementType()!, visited);
        }

        return typeof(Delegate).IsAssignableFrom(type)
            ? type.GetMethod(nameof(Action.Invoke)) is { } invoke && CanCarryQuery(invoke.ReturnType, visited)
            : type.GetGenericArguments().Any(argument => CanCarryQuery(argument, visited));
    }

    private static Type[] ElementTypes(Type type) =>
    [
        .. type.GetInterfaces()
            .Append(type)
            .Where(candidate => candidate.IsGenericType &&
                candidate.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            .Select(candidate => candidate.GetGenericArguments()[0])
    ];
}
