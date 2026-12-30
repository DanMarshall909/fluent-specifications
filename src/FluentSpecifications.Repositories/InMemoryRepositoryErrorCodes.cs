namespace FluentSpecifications;

/// <summary>
/// The stable codes of the translation errors reported by <see cref="InMemoryReadRepository{T}"/>.
/// </summary>
public static class InMemoryRepositoryErrorCodes
{
    /// <summary>A sort field selects values that have no ordering.</summary>
    public const string SortFieldNotComparable = "in-memory-sort-field-not-comparable";
}
