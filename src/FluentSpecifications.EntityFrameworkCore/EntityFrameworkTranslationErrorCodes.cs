namespace FluentSpecifications.EntityFrameworkCore;

/// <summary>
/// The stable codes of the translation errors reported by the EF Core adapter.
/// </summary>
public static class EntityFrameworkTranslationErrorCodes
{
    /// <summary>The context does not use a relational provider.</summary>
    public const string ProviderNotRelational = "ef-core-provider-not-relational";

    /// <summary>
    /// The entity set cannot be queried at all, for example because the type is not mapped
    /// or its global query filter cannot be translated. No rule is at fault.
    /// </summary>
    public const string EntitySetUnqueryable = "ef-core-entity-set-unqueryable";

    /// <summary>EF Core could not translate one rule.</summary>
    public const string RuleTranslationFailed = "ef-core-translation-failed";

    /// <summary>Every rule translates on its own, but the composition does not.</summary>
    public const string CompositionTranslationFailed = "ef-core-composition-translation-failed";

    /// <summary>EF Core could not translate one sort field.</summary>
    public const string SortTranslationFailed = "ef-core-sort-translation-failed";

    /// <summary>The filter and every sort translate on their own, but the search does not.</summary>
    public const string SearchTranslationFailed = "ef-core-search-translation-failed";

    /// <summary>A rule or sort calls <c>IgnoreQueryFilters</c>, or captures a query that does, and was refused.</summary>
    public const string QueryFilterBypass = "ef-core-query-filter-bypass-refused";

    /// <summary>
    /// A rule or sort gets a query or a sequence from a method or delegate, so it cannot be
    /// checked for <c>IgnoreQueryFilters</c> without running that code, and was refused.
    /// </summary>
    public const string UninspectableQuerySource = "ef-core-uninspectable-query-source-refused";
}
