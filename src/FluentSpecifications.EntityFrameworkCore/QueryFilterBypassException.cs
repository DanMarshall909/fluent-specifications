namespace FluentSpecifications.EntityFrameworkCore;

/// <summary>
/// Stops EF Core from compiling a query. The adapter reports it as
/// <see cref="EntityFrameworkTranslationErrorCodes.QueryFilterBypass"/>.
/// </summary>
internal sealed class QueryFilterBypassException() : InvalidOperationException(
    "The query calls IgnoreQueryFilters, which would remove global query filters from the whole query.");
