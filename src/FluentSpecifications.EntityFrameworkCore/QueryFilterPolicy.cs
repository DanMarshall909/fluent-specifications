using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace FluentSpecifications.EntityFrameworkCore;

/// <summary>
/// Decides how the queries of one context are kept from ignoring its global query filters.
/// </summary>
internal sealed class QueryFilterPolicy
{
    /// <summary>What happens without the guard unless the application says otherwise.</summary>
    public const MissingQueryFilterGuard Default = MissingQueryFilterGuard.Refuse;

    private readonly DbContext _context;
    private readonly MissingQueryFilterGuard _whenGuardIsMissing;
    private bool? _isGuarded;
    private bool? _hasQueryFilters;

    public QueryFilterPolicy(DbContext context, MissingQueryFilterGuard whenGuardIsMissing)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!Enum.IsDefined(whenGuardIsMissing))
        {
            throw new ArgumentOutOfRangeException(nameof(whenGuardIsMissing), whenGuardIsMissing, null);
        }

        _context = context;
        _whenGuardIsMissing = whenGuardIsMissing;
    }

    private bool IsGuarded => _isGuarded ??=
        QueryFilterInterceptor.IsRegistered(_context.GetService<IDbContextOptions>());

    private bool HasQueryFilters => _hasQueryFilters ??=
        _context.Model.GetEntityTypes().Any(type => type.GetDeclaredQueryFilters().Count > 0);

    /// <summary>The set that every query of the adapter starts from.</summary>
    public IQueryable<T> Set<T>()
        where T : class =>
        IsGuarded ? QueryFilterInterceptor.Mark(_context.Set<T>()) : _context.Set<T>();

    /// <summary>Refuses to query a model whose filters nothing would guard.</summary>
    public TranslationError? RefuseMissingGuard()
    {
        if (IsGuarded || !HasQueryFilters || _whenGuardIsMissing != MissingQueryFilterGuard.Refuse)
        {
            return null;
        }

        return new TranslationError(
            EntityFrameworkTranslationErrorCodes.QueryFilterGuardMissing,
            $"The model of '{_context.GetType().Name}' declares global query filters, but nothing stops a rule from removing them. Call options.{nameof(SpecificationQueryFilterGuardExtensions.UseSpecificationQueryFilterGuard)}() where the context is configured.",
            "$");
    }

    /// <summary>
    /// Looks for a bypass before EF Core sees the expression, which gives an early and precise error.
    /// With the guard this is a courtesy; without it, it is the only check. In both cases the caller
    /// must use the pinned expression, so that EF Core gets the values that were inspected.
    /// </summary>
    /// <param name="expression">The predicate or sort selector.</param>
    /// <param name="subject">Names the rule or sort at the start of the message.</param>
    /// <param name="nodePath">Where the rule or sort sits.</param>
    /// <param name="ruleId">The ID of the rule, when there is one.</param>
    /// <param name="pinned">The expression with the captured values that were inspected.</param>
    public TranslationError? Inspect<TLambda>(
        TLambda expression,
        string subject,
        string nodePath,
        string? ruleId,
        out TLambda pinned)
        where TLambda : LambdaExpression
    {
        var inspector = new QuerySourceInspector(_context);
        pinned = inspector.InspectAndPin(expression);

        if (inspector.IgnoresQueryFilters)
        {
            return Bypass(subject, nodePath, ruleId);
        }

        return !IsGuarded && inspector.UninspectableSource is { } source && HasQueryFilters
            ? new TranslationError(
                EntityFrameworkTranslationErrorCodes.UninspectableQuerySource,
                $"{subject} gets a query, sequence, or expression from {source}, which cannot be checked for IgnoreQueryFilters without running it. Assign the complete query, sequence, or predicate expression to a variable before defining the rule and use the variable, or register {nameof(SpecificationQueryFilterGuardExtensions.UseSpecificationQueryFilterGuard)} on the context.",
                nodePath,
                ruleId)
            : null;
    }

    /// <summary>Reports a bypass, found by inspection or, when there is a cause, by the guard.</summary>
    public static TranslationError Bypass(
        string subject,
        string nodePath,
        string? ruleId = null,
        QueryFilterBypassException? cause = null) => new(
            EntityFrameworkTranslationErrorCodes.QueryFilterBypass,
            $"{subject} calls IgnoreQueryFilters, which would remove global query filters from the whole query.",
            nodePath,
            ruleId)
        {
            Exception = cause
        };
}
