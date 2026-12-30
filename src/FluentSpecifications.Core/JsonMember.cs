using System.Text.Json;

namespace FluentSpecifications;

/// <summary>
/// Rejects nulls that System.Text.Json would otherwise store in non-nullable members.
/// Malformed JSON is then a <see cref="JsonException"/> instead of an argument error or a null
/// that surfaces later.
/// </summary>
internal static class JsonMember
{
    public static TValue NotNull<TValue>(TValue? value, string member)
        where TValue : class =>
        value ?? throw new JsonException($"The JSON member '{member}' must not be null.");

    public static TEnum Defined<TEnum>(TEnum value, string member)
        where TEnum : struct, Enum =>
        Enum.IsDefined(value)
            ? value
            : throw new JsonException($"The JSON member '{member}' has an undefined value.");

    public static string NotBlank(string? value, string member) =>
        string.IsNullOrWhiteSpace(value)
            ? throw new JsonException($"The JSON member '{member}' must not be null or blank.")
            : value;

    public static IReadOnlyList<TItem> NoNulls<TItem>(IReadOnlyList<TItem>? items, string member)
        where TItem : class =>
        NotNull(items, member).Any(static item => item is null)
            ? throw new JsonException($"The JSON member '{member}' must not contain null.")
            : items!;
}
