namespace FluentSpecifications.EntityFrameworkCore;

/// <summary>
/// Says what the EF Core adapter does when the model declares a global query filter but the
/// context was not configured with
/// <see cref="SpecificationQueryFilterGuardExtensions.UseSpecificationQueryFilterGuard(Microsoft.EntityFrameworkCore.DbContextOptionsBuilder)"/>.
/// It has no effect when the guard is registered, or when the model has no query filters.
/// </summary>
public enum MissingQueryFilterGuard
{
    /// <summary>
    /// Refuse every rule and search with
    /// <see cref="EntityFrameworkTranslationErrorCodes.QueryFilterGuardMissing"/>. This is the default.
    /// </summary>
    Refuse,

    /// <summary>
    /// Run, and only inspect rules and sorts for <c>IgnoreQueryFilters</c> beforehand. Inspection is
    /// best effort: it refuses sources it cannot inspect, and code that answers differently when
    /// EF Core runs it can still remove the query filters.
    /// </summary>
    InspectRulesOnly
}
