using System.Collections;

namespace FluentSpecifications.EntityFrameworkCore;

/// <summary>Copies framework collections, so that later changes to the original do not matter.</summary>
internal static class CollectionCopy
{
    private static readonly string[] ImmutableNamespaces =
        [typeof(System.Collections.Immutable.ImmutableArray).Namespace!, typeof(System.Collections.Frozen.FrozenSet).Namespace!];

    /// <summary>
    /// Whether a collection of this type can be copied without running code of the application, or
    /// cannot change in the first place.
    /// </summary>
    public static bool IsPossible(Type type) =>
        type.IsSZArray ||
        IsImmutable(type) ||
        (type.IsGenericType && type.GetGenericTypeDefinition() is var definition &&
            (definition == typeof(List<>) || definition == typeof(Dictionary<,>)));

    /// <summary>A collection of the same type, or null when the new elements do not fit.</summary>
    /// <param name="original">The collection, whose type can be copied.</param>
    /// <param name="elements">Its elements. A dictionary has its keys first and then its values.</param>
    /// <param name="replacements">The elements of the copy, in the same order.</param>
    public static object? Of(
        IEnumerable original,
        IReadOnlyList<object?> elements,
        IReadOnlyList<object?> replacements)
    {
        var type = original.GetType();
        if (IsImmutable(type))
        {
            return AreSame(elements, replacements, elements.Count) ? original : null;
        }

        var elementType = type.IsSZArray ? type.GetElementType()! : type.GetGenericArguments()[^1];
        if (replacements.Any(element => element is not null && !elementType.IsInstanceOfType(element)) &&
            original is not IDictionary)
        {
            return null;
        }

        if (type.IsSZArray)
        {
            var array = Array.CreateInstance(elementType, replacements.Count);
            for (var index = 0; index < replacements.Count; index++)
            {
                array.SetValue(replacements[index], index);
            }

            return array;
        }

        if (original is not IDictionary)
        {
            var list = (IList)Activator.CreateInstance(type)!;
            foreach (var element in replacements)
            {
                list.Add(element);
            }

            return list;
        }

        var count = elements.Count / 2;
        if (!AreSame(elements, replacements, count) ||
            replacements.Skip(count).Any(value => value is not null && !elementType.IsInstanceOfType(value)))
        {
            return null;
        }

        var comparer = type.GetProperty(nameof(Dictionary<,>.Comparer))!.GetValue(original);
        var dictionary = (IDictionary)Activator.CreateInstance(type, comparer)!;
        for (var index = 0; index < count; index++)
        {
            dictionary.Add(replacements[index]!, replacements[count + index]);
        }

        return dictionary;
    }

    private static bool AreSame(IReadOnlyList<object?> left, IReadOnlyList<object?> right, int count) =>
        left.Take(count).Zip(right.Take(count)).All(pair => ReferenceEquals(pair.First, pair.Second));

    private static bool IsImmutable(Type type) =>
        QuerySourceInspector.IsPlatformType(type) && ImmutableNamespaces.Contains(type.Namespace);
}
