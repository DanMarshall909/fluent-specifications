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
    /// Run, and only inspect rules and sorts for <c>IgnoreQueryFilters</c> beforehand. Inspection
    /// refuses sources it cannot see and gives EF Core the captured values it inspected, but it has to
    /// predict what EF Core uses as a query. Only the guard checks the query that EF Core compiles.
    /// </summary>
    InspectRulesOnly
}
