using Microsoft.EntityFrameworkCore;

namespace FluentSpecifications.EntityFrameworkCore;

/// <summary>
/// Registers the guard that keeps global query filters active in repository queries.
/// </summary>
public static class SpecificationQueryFilterGuardExtensions
{
    /// <summary>
    /// Makes EF Core refuse to compile a query run by this library's EF Core adapter when a rule or
    /// sort brings <c>IgnoreQueryFilters</c> into it. Register it on every context whose model
    /// declares a global query filter.
    /// </summary>
    /// <remarks>
    /// The guard is an EF Core query interceptor. It checks the expression tree that EF Core is about
    /// to compile, after captured values and queries have become part of it. It leaves the
    /// application's own queries alone, and registering it more than once has no further effect.
    /// </remarks>
    /// <param name="optionsBuilder">The builder that configures the context.</param>
    /// <returns>The same builder, so that calls can be chained.</returns>
    public static DbContextOptionsBuilder UseSpecificationQueryFilterGuard(
        this DbContextOptionsBuilder optionsBuilder)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);
        return QueryFilterInterceptor.IsRegistered(optionsBuilder.Options)
            ? optionsBuilder
            : optionsBuilder.AddInterceptors(QueryFilterInterceptor.Instance);
    }

    /// <inheritdoc cref="UseSpecificationQueryFilterGuard(DbContextOptionsBuilder)"/>
    /// <typeparam name="TContext">The type of context being configured.</typeparam>
    public static DbContextOptionsBuilder<TContext> UseSpecificationQueryFilterGuard<TContext>(
        this DbContextOptionsBuilder<TContext> optionsBuilder)
        where TContext : DbContext
    {
        UseSpecificationQueryFilterGuard((DbContextOptionsBuilder)optionsBuilder);
        return optionsBuilder;
    }
}
