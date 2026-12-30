using System.Linq.Expressions;
using FluentSpecifications.Expressions;
using Microsoft.EntityFrameworkCore;

namespace FluentSpecifications.EntityFrameworkCore;

public sealed class RelationalSpecTranslator<T> :
    ISpecTranslator<T, Expression<Func<T, bool>>>
    where T : class
{
    private readonly DbContext _context;
    private readonly ExpressionSpecTranslator<T> _expressionTranslator = new();

    public RelationalSpecTranslator(DbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _context = context;
    }

    public Preparation<Expression<Func<T, bool>>> Prepare(Spec<T> specification)
    {
        ArgumentNullException.ThrowIfNull(specification);

        if (!_context.Database.IsRelational())
        {
            return Preparation<Expression<Func<T, bool>>>.Failed(
            [
                new TranslationError(
                    EntityFrameworkTranslationErrorCodes.ProviderNotRelational,
                    "Relational specification preparation requires an EF Core relational provider.",
                    "$")
            ]);
        }

        var bypasses = Inspect(specification, "$", RefuseQueryFilterBypass);
        if (bypasses.Count > 0)
        {
            return Preparation<Expression<Func<T, bool>>>.Failed(bypasses);
        }

        var expression = _expressionTranslator.Prepare(specification).GetPlanOrThrow();
        try
        {
            _ = _context.Set<T>().Where(expression).ToQueryString();
            return Preparation<Expression<Func<T, bool>>>.Succeeded(expression);
        }
        catch (Exception exception) when (IsTranslationException(exception))
        {
            // Probe the bare set first: if it fails, no rule is at fault.
            if (ProbeEntitySet() is { } unqueryable)
            {
                return Preparation<Expression<Func<T, bool>>>.Failed([unqueryable]);
            }

            var leafErrors = Inspect(specification, "$", PreflightLeaf);
            if (leafErrors.Count > 0)
            {
                return Preparation<Expression<Func<T, bool>>>.Failed(leafErrors);
            }

            return Preparation<Expression<Func<T, bool>>>.Failed(
            [
                new TranslationError(
                    EntityFrameworkTranslationErrorCodes.CompositionTranslationFailed,
                    "EF Core could not translate the composed specification.",
                    "$")
                {
                    Exception = exception
                }
            ]);
        }
    }

    private static TranslationError? RefuseQueryFilterBypass(
        RuleDescriptor rule,
        Expression<Func<T, bool>> predicate,
        string nodePath) =>
        QueryFilterBypassDetector.IgnoresQueryFilters(predicate)
            ? new TranslationError(
                EntityFrameworkTranslationErrorCodes.QueryFilterBypass,
                $"Rule '{rule.Name}' calls IgnoreQueryFilters, which would remove global query filters from the whole query.",
                nodePath,
                rule.Id)
            : null;

    private TranslationError? ProbeEntitySet()
    {
        try
        {
            _ = _context.Set<T>().ToQueryString();
            return null;
        }
        catch (Exception exception) when (IsTranslationException(exception))
        {
            return new TranslationError(
                EntityFrameworkTranslationErrorCodes.EntitySetUnqueryable,
                $"EF Core cannot query the '{typeof(T).Name}' entity set. See the inner exception.",
                "$")
            {
                Exception = exception
            };
        }
    }

    private TranslationError? PreflightLeaf(
        RuleDescriptor rule,
        Expression<Func<T, bool>> predicate,
        string nodePath)
    {
        try
        {
            _ = _context.Set<T>().Where(predicate).ToQueryString();
            return null;
        }
        catch (Exception exception) when (IsTranslationException(exception))
        {
            return new TranslationError(
                EntityFrameworkTranslationErrorCodes.RuleTranslationFailed,
                $"EF Core could not translate rule '{rule.Name}'.",
                nodePath,
                rule.Id)
            {
                Exception = exception
            };
        }
    }

    private static IReadOnlyList<TranslationError> Inspect(
        Spec<T> specification,
        string nodePath,
        Func<RuleDescriptor, Expression<Func<T, bool>>, string, TranslationError?> inspectLeaf) =>
        specification.Accept(new LeafInspector(nodePath, inspectLeaf));

    private static bool IsTranslationException(Exception exception) =>
        exception is InvalidOperationException or NotSupportedException;

    private sealed class LeafInspector(
        string nodePath,
        Func<RuleDescriptor, Expression<Func<T, bool>>, string, TranslationError?> inspectLeaf) :
        ISpecVisitor<T, IReadOnlyList<TranslationError>>
    {
        public IReadOnlyList<TranslationError> VisitAlways() => [];

        public IReadOnlyList<TranslationError> VisitNever() => [];

        public IReadOnlyList<TranslationError> VisitLeaf(
            RuleDescriptor rule,
            Expression<Func<T, bool>> predicate) =>
            inspectLeaf(rule, predicate, nodePath) is { } error ? [error] : [];

        public IReadOnlyList<TranslationError> VisitNamed(RuleDescriptor rule, Spec<T> child) =>
            Inspect(child, $"{nodePath}.rule", inspectLeaf);

        public IReadOnlyList<TranslationError> VisitAnd(Spec<T> left, Spec<T> right) =>
        [
            .. Inspect(left, $"{nodePath}.left", inspectLeaf),
            .. Inspect(right, $"{nodePath}.right", inspectLeaf)
        ];

        public IReadOnlyList<TranslationError> VisitOr(Spec<T> left, Spec<T> right) =>
        [
            .. Inspect(left, $"{nodePath}.left", inspectLeaf),
            .. Inspect(right, $"{nodePath}.right", inspectLeaf)
        ];

        public IReadOnlyList<TranslationError> VisitNot(Spec<T> child) =>
            Inspect(child, $"{nodePath}.not", inspectLeaf);
    }
}
