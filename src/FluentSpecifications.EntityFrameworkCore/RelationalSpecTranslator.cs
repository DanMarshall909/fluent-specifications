using System.Linq.Expressions;
using FluentSpecifications.Expressions;
using Microsoft.EntityFrameworkCore;

namespace FluentSpecifications.EntityFrameworkCore;

public sealed class RelationalSpecTranslator<T> :
    ISpecTranslator<T, Expression<Func<T, bool>>>
    where T : class
{
    private readonly DbContext _context;
    private readonly QueryFilterPolicy _filters;
    private readonly ExpressionSpecTranslator<T> _expressionTranslator = new();

    /// <summary>
    /// Creates a translator for a context. It refuses a model with global query filters unless the
    /// context has the query filter guard.
    /// </summary>
    public RelationalSpecTranslator(DbContext context)
        : this(context, QueryFilterPolicy.Default)
    {
    }

    /// <summary>
    /// Creates a translator and says what to do when the query filter guard is not registered.
    /// </summary>
    public RelationalSpecTranslator(DbContext context, MissingQueryFilterGuard whenGuardIsMissing)
        : this(context, new QueryFilterPolicy(context, whenGuardIsMissing))
    {
    }

    internal RelationalSpecTranslator(DbContext context, QueryFilterPolicy filters)
    {
        _context = context;
        _filters = filters;
    }

    /// <summary>
    /// Translates a rule without executing it. The guarantee about global query filters covers the
    /// queries that the repository and executor run, not a query that you build from this plan.
    /// The plan keeps the captured queries, predicates, and sequences that it was prepared with.
    /// </summary>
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

        if (CheckModel() is { } refused)
        {
            return Preparation<Expression<Func<T, bool>>>.Failed([refused]);
        }

        // The same rule can occur more than once. Its captured values are still read only once.
        var pinned = new Dictionary<Expression<Func<T, bool>>, Expression<Func<T, bool>>>(
            ReferenceEqualityComparer.Instance);
        var refusals = Inspect(specification, "$", (rule, predicate, nodePath) =>
        {
            if (pinned.ContainsKey(predicate))
            {
                return null;
            }

            var error = _filters.Inspect(predicate, Subject(rule), nodePath, rule.Id, out var safe);
            if (error is null)
            {
                pinned.Add(predicate, safe);
            }

            return error;
        });
        if (refusals.Count > 0)
        {
            return Preparation<Expression<Func<T, bool>>>.Failed(refusals);
        }

        var expression = _expressionTranslator
            .Prepare(specification.Accept(new LeafReplacer(pinned)))
            .GetPlanOrThrow();
        try
        {
            _ = _filters.Set<T>().Where(expression).ToQueryString();
            return Preparation<Expression<Func<T, bool>>>.Succeeded(expression);
        }
        catch (Exception exception) when (TranslationFailure.Is(exception))
        {
            // Probe the bare set first: if it fails, no rule is at fault.
            if (ProbeEntitySet() is { } unqueryable)
            {
                return Preparation<Expression<Func<T, bool>>>.Failed([unqueryable]);
            }

            var leafErrors = Inspect(
                specification,
                "$",
                (rule, predicate, nodePath) => PreflightLeaf(rule, pinned[predicate], nodePath));
            if (leafErrors.Count > 0)
            {
                return Preparation<Expression<Func<T, bool>>>.Failed(leafErrors);
            }

            if (exception is QueryFilterBypassException bypass)
            {
                return Preparation<Expression<Func<T, bool>>>.Failed(
                    [QueryFilterPolicy.Bypass("The specification", "$", cause: bypass)]);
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

    private TranslationError? CheckModel()
    {
        try
        {
            return _filters.RefuseMissingGuard();
        }
        catch (Exception exception) when (TranslationFailure.Is(exception))
        {
            return Unqueryable(exception);
        }
    }

    private TranslationError? ProbeEntitySet()
    {
        try
        {
            _ = _filters.Set<T>().ToQueryString();
            return null;
        }
        catch (Exception exception) when (TranslationFailure.Is(exception))
        {
            return Unqueryable(exception);
        }
    }

    private static TranslationError Unqueryable(Exception exception) => new(
        EntityFrameworkTranslationErrorCodes.EntitySetUnqueryable,
        $"EF Core cannot query the '{typeof(T).Name}' entity set. See the inner exception.",
        "$")
    {
        Exception = exception
    };

    private TranslationError? PreflightLeaf(
        RuleDescriptor rule,
        Expression<Func<T, bool>> predicate,
        string nodePath)
    {
        try
        {
            _ = _filters.Set<T>().Where(predicate).ToQueryString();
            return null;
        }
        catch (QueryFilterBypassException bypass)
        {
            return QueryFilterPolicy.Bypass(Subject(rule), nodePath, rule.Id, bypass);
        }
        catch (Exception exception) when (TranslationFailure.Is(exception))
        {
            return new TranslationError(
                EntityFrameworkTranslationErrorCodes.RuleTranslationFailed,
                $"EF Core could not translate rule '{rule.Name}'.{TranslationFailure.Detail(exception)}",
                nodePath,
                rule.Id)
            {
                Exception = exception
            };
        }
    }

    private static string Subject(RuleDescriptor rule) => $"Rule '{rule.Name}'";

    private static IReadOnlyList<TranslationError> Inspect(
        Spec<T> specification,
        string nodePath,
        Func<RuleDescriptor, Expression<Func<T, bool>>, string, TranslationError?> inspectLeaf) =>
        specification.Accept(new LeafInspector(nodePath, inspectLeaf));

    /// <summary>Rebuilds a specification around other predicates.</summary>
    private sealed class LeafReplacer(
        IReadOnlyDictionary<Expression<Func<T, bool>>, Expression<Func<T, bool>>> replacements) :
        ISpecVisitor<T, Spec<T>>
    {
        public Spec<T> VisitAlways() => Spec.Always<T>();

        public Spec<T> VisitNever() => Spec.Never<T>();

        public Spec<T> VisitLeaf(RuleDescriptor rule, Expression<Func<T, bool>> predicate) =>
            Spec.Define(rule.Id, rule.Name, replacements[predicate]);

        // Names do not reach the query.
        public Spec<T> VisitNamed(RuleDescriptor rule, Spec<T> child) => child.Accept(this);

        public Spec<T> VisitAnd(Spec<T> left, Spec<T> right) => left.Accept(this).And(right.Accept(this));

        public Spec<T> VisitOr(Spec<T> left, Spec<T> right) => left.Accept(this).Or(right.Accept(this));

        public Spec<T> VisitNot(Spec<T> child) => child.Accept(this).Not;
    }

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
