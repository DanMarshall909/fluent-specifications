using System.Runtime.CompilerServices;

namespace FluentSpecifications;

/// <summary>
/// Rejects values that a diagnostic record must not hold, whichever way it is constructed.
/// </summary>
internal static class Member
{
    public static TValue NotNull<TValue>(TValue value, [CallerMemberName] string member = "")
        where TValue : class
    {
        ArgumentNullException.ThrowIfNull(value, member);
        return value;
    }

    public static TEnum Defined<TEnum>(TEnum value, [CallerMemberName] string member = "")
        where TEnum : struct, Enum =>
        Enum.IsDefined(value)
            ? value
            : throw new ArgumentOutOfRangeException(member, value, "The value is not defined.");

    public static TItems NoNulls<TItems>(TItems items, [CallerMemberName] string member = "")
        where TItems : class, IEnumerable<object> =>
        NotNull(items, member).Any(static item => item is null)
            ? throw new ArgumentException("The collection cannot contain null elements.", member)
            : items;
}
