using System.Diagnostics;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using System.Text;

namespace FluentSpecifications;

public delegate Spec<T> SpecConnector<T>(Spec<T> right);

public sealed class Spec<T>
{
    private readonly SpecNode<T> _node;

    internal Spec(SpecNode<T> node)
    {
        _node = node;
    }

    public SpecConnector<T> And => right => Compose(right, static (left, value) => new AndNode<T>(left, value));

    public SpecConnector<T> Or => right => Compose(right, static (left, value) => new OrNode<T>(left, value));

    /// <summary>
    /// This rule wrapped in a negation, without the simplification that <see cref="Not"/>
    /// applies, so that a connector's negation always appears in the rule tree.
    /// </summary>
    internal Spec<T> Negated => new(new NotNode<T>(_node));

    public Spec<T> Not => _node switch
    {
        NotNode<T> not => new Spec<T>(not.Child),
        AlwaysNode<T> => Spec.Never<T>(),
        NeverNode<T> => Spec.Always<T>(),
        _ => new Spec<T>(new NotNode<T>(_node))
    };

    public bool Matches(T candidate) => SpecEvaluator.Matches(_node, candidate);

    public CheckResult Check(T candidate, CheckOptions? options = null) =>
        SpecEvaluator.Check(_node, candidate, options ?? CheckOptions.Complete);

    public TResult Accept<TResult>(ISpecVisitor<T, TResult> visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);

        return _node switch
        {
            AlwaysNode<T> => visitor.VisitAlways(),
            NeverNode<T> => visitor.VisitNever(),
            LeafNode<T> leaf => visitor.VisitLeaf(leaf.Metadata, leaf.Predicate),
            NamedNode<T> named => visitor.VisitNamed(
                named.Metadata,
                new Spec<T>(named.Child)),
            AndNode<T> and => visitor.VisitAnd(
                new Spec<T>(and.Left),
                new Spec<T>(and.Right)),
            OrNode<T> or => visitor.VisitOr(
                new Spec<T>(or.Left),
                new Spec<T>(or.Right)),
            NotNode<T> not => visitor.VisitNot(new Spec<T>(not.Child)),
            _ => throw new UnreachableException($"Unknown specification node: {_node.GetType().Name}.")
        };
    }

    public Spec<T> Named(
        string id,
        string name,
        string? failure = null,
        string? code = null,
        string? path = null,
        IReadOnlyDictionary<string, object?>? context = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        return new Spec<T>(new NamedNode<T>(
            new RuleDescriptor(id, name, failure, code, path, context),
            _node));
    }

    public override string ToString() => SpecRenderer.Render(_node);

    private Spec<T> Compose(
        Spec<T> right,
        Func<SpecNode<T>, SpecNode<T>, SpecNode<T>> compose)
    {
        ArgumentNullException.ThrowIfNull(right);
        return new Spec<T>(compose(_node, right._node));
    }
}

public static class Spec
{
    /// <summary>The rule ID of a failure reported by a negation.</summary>
    public const string NegationRuleId = "spec.not";

    /// <summary>The rule ID of the failure that groups the alternatives of an Or.</summary>
    public const string AlternativesRuleId = "spec.or";

    /// <summary>The rule ID of <see cref="Always{T}"/>.</summary>
    public const string AlwaysRuleId = "spec.always";

    /// <summary>The rule ID of <see cref="Never{T}"/>.</summary>
    public const string NeverRuleId = "spec.never";

    public static Spec<T> For<T>(
        string id,
        string name,
        Expression<Func<T, bool>> predicate,
        string? failure = null,
        string? code = null,
        string? path = null,
        IReadOnlyDictionary<string, object?>? context = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(predicate);

        return new Spec<T>(new LeafNode<T>(
            new RuleDescriptor(id, name, failure, code, path, context),
            predicate));
    }

    /// <summary>
    /// Defines a rule named after the property or method that declares it:
    /// a rule declared by <c>HasDeliveryAddress</c> is named <c>Has delivery address</c>.
    /// </summary>
    /// <remarks>
    /// The compiler supplies <c>declaringMember</c>. To choose a different name,
    /// pass it to the overload that takes one.
    /// </remarks>
    public static Spec<T> For<T>(
        string id,
        Expression<Func<T, bool>> predicate,
        string? failure = null,
        string? code = null,
        string? path = null,
        IReadOnlyDictionary<string, object?>? context = null,
        [CallerMemberName] string declaringMember = "") =>
        For(id, RuleName.FromMember(declaringMember), predicate, failure, code, path, context);

    public static Spec<T> Always<T>() => SpecConstants<T>.Always;

    public static Spec<T> Never<T>() => SpecConstants<T>.Never;

    public static Spec<T> AllOf<T>(IEnumerable<Spec<T>> specifications)
    {
        var snapshot = Snapshot(specifications);
        if (snapshot.Length == 0)
        {
            return Always<T>();
        }

        var result = snapshot[0];
        for (var index = 1; index < snapshot.Length; index++)
        {
            result = result.And(snapshot[index]);
        }

        return result;
    }

    public static Spec<T> AnyOf<T>(IEnumerable<Spec<T>> specifications)
    {
        var snapshot = Snapshot(specifications);
        if (snapshot.Length == 0)
        {
            return Never<T>();
        }

        var result = snapshot[0];
        for (var index = 1; index < snapshot.Length; index++)
        {
            result = result.Or(snapshot[index]);
        }

        return result;
    }

    private static Spec<T>[] Snapshot<T>(IEnumerable<Spec<T>> specifications)
    {
        ArgumentNullException.ThrowIfNull(specifications);
        var snapshot = specifications.ToArray();

        if (snapshot.Any(static specification => specification is null))
        {
            throw new ArgumentException(
                "A specification collection cannot contain null elements.",
                nameof(specifications));
        }

        return snapshot;
    }
}

internal static class SpecConstants<T>
{
    public static readonly Spec<T> Always = new(new AlwaysNode<T>());

    public static readonly Spec<T> Never = new(new NeverNode<T>());
}

internal abstract record SpecNode<T>;

internal sealed record AlwaysNode<T> : SpecNode<T>;

internal sealed record NeverNode<T> : SpecNode<T>;

internal sealed record NamedNode<T>(RuleDescriptor Metadata, SpecNode<T> Child) : SpecNode<T>;

internal sealed record LeafNode<T> : SpecNode<T>
{
    private readonly Lazy<Func<T, bool>> _compiled;

    public LeafNode(RuleDescriptor metadata, Expression<Func<T, bool>> predicate)
    {
        Metadata = metadata;
        Predicate = predicate;
        _compiled = new Lazy<Func<T, bool>>(
            predicate.Compile,
            LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public RuleDescriptor Metadata { get; }

    public Expression<Func<T, bool>> Predicate { get; }

    public bool Matches(T candidate) => _compiled.Value(candidate);
}

internal sealed record AndNode<T>(SpecNode<T> Left, SpecNode<T> Right) : SpecNode<T>;

internal sealed record OrNode<T>(SpecNode<T> Left, SpecNode<T> Right) : SpecNode<T>;

internal sealed record NotNode<T>(SpecNode<T> Child) : SpecNode<T>;

internal static class SpecEvaluator
{
    private const string RootPath = "$";
    private const string PathSeparator = ".";
    private const string LeftStep = "left";
    private const string RightStep = "right";
    private const string NamedStep = "rule";
    private const string NegatedStep = "not";

    public static bool Matches<T>(SpecNode<T> node, T candidate)
    {
        try
        {
            return MatchesNode(node, candidate);
        }
        catch (LeafEvaluationFailure failure)
        {
            throw new SpecificationEvaluationException(
                failure.Rule.Id,
                failure.Rule.Name,
                failure.NodePath(),
                failure.InnerException!);
        }
    }

    public static CheckResult Check<T>(
        SpecNode<T> node,
        T candidate,
        CheckOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var result = CheckNode(node, candidate, options.Mode, RootPath, explainMatch: false);
        return new CheckResult(result.Outcome, result.Failures, result.Errors, result.IsComplete);
    }

    // Matches is the hot path, so it does not track where it is in the tree. The
    // path is only needed when a rule throws, and is rebuilt then by MatchesChild.
    private static bool MatchesNode<T>(SpecNode<T> node, T candidate) => node switch
    {
        AlwaysNode<T> => true,
        NeverNode<T> => false,
        LeafNode<T> leaf => MatchLeaf(leaf, candidate),
        NamedNode<T> named => MatchesChild(named.Child, candidate, NamedStep),
        AndNode<T> and =>
            MatchesChild(and.Left, candidate, LeftStep) &&
            MatchesChild(and.Right, candidate, RightStep),
        OrNode<T> or =>
            MatchesChild(or.Left, candidate, LeftStep) ||
            MatchesChild(or.Right, candidate, RightStep),
        NotNode<T> not => !MatchesChild(not.Child, candidate, NegatedStep),
        _ => throw new UnreachableException($"Unknown specification node: {node.GetType().Name}.")
    };

    // The filter never handles the failure. It runs while the failure passes this
    // frame, innermost first, which records the step without unwinding the stack.
    private static bool MatchesChild<T>(SpecNode<T> child, T candidate, string step)
    {
        try
        {
            return MatchesNode(child, candidate);
        }
        catch (LeafEvaluationFailure failure) when (failure.PassesThrough(step))
        {
            throw;
        }
    }

    private static bool MatchLeaf<T>(LeafNode<T> leaf, T candidate)
    {
        try
        {
            return leaf.Matches(candidate);
        }
        catch (Exception exception)
        {
            throw new LeafEvaluationFailure(leaf.Metadata, exception);
        }
    }

    /// <summary>
    /// Carries a broken rule up to the root of the evaluation, collecting the steps
    /// that lead to it on the way.
    /// </summary>
    private sealed class LeafEvaluationFailure(RuleDescriptor rule, Exception cause)
        : Exception(null, cause)
    {
        private readonly List<string> _stepsFromLeaf = [];

        public RuleDescriptor Rule { get; } = rule;

        public bool PassesThrough(string step)
        {
            _stepsFromLeaf.Add(step);
            return false;
        }

        public string NodePath()
        {
            var path = new StringBuilder(RootPath);
            for (var index = _stepsFromLeaf.Count - 1; index >= 0; index--)
            {
                path.Append(PathSeparator).Append(_stepsFromLeaf[index]);
            }

            return path.ToString();
        }
    }

    // explainMatch is set underneath a negation, where the rules that matched are
    // the reason for a failure and so have to be collected as well.
    private static NodeCheck CheckNode<T>(
        SpecNode<T> node,
        T candidate,
        DiagnosticMode mode,
        string nodePath,
        bool explainMatch) => node switch
        {
            AlwaysNode<T> => explainMatch
                ? NodeCheck.PassedBecause(Matched(AlwaysDescriptor, nodePath))
                : NodeCheck.Passed,
            NeverNode<T> => NodeCheck.Failed(Failure(RuleFailureKind.Rule, NeverDescriptor, nodePath)),
            LeafNode<T> leaf => CheckLeaf(leaf, candidate, nodePath, explainMatch),
            NamedNode<T> named => CheckNamed(named, candidate, mode, nodePath, explainMatch),
            AndNode<T> and => CheckAnd(and, candidate, mode, nodePath, explainMatch),
            OrNode<T> or => CheckOr(or, candidate, mode, nodePath, explainMatch),
            NotNode<T> not => CheckNot(not, candidate, mode, nodePath),
            _ => throw new UnreachableException($"Unknown specification node: {node.GetType().Name}.")
        };

    private static NodeCheck CheckLeaf<T>(
        LeafNode<T> leaf,
        T candidate,
        string nodePath,
        bool explainMatch)
    {
        try
        {
            if (!leaf.Matches(candidate))
            {
                return NodeCheck.Failed(Failure(RuleFailureKind.Rule, leaf.Metadata, nodePath));
            }

            return explainMatch
                ? NodeCheck.PassedBecause(Matched(leaf.Metadata, nodePath))
                : NodeCheck.Passed;
        }
        catch (Exception exception)
        {
            return NodeCheck.Error(new EvaluationError(
                leaf.Metadata.Id,
                leaf.Metadata.Name,
                nodePath,
                exception));
        }
    }

    private static NodeCheck CheckNamed<T>(
        NamedNode<T> named,
        T candidate,
        DiagnosticMode mode,
        string nodePath,
        bool explainMatch)
    {
        var child = CheckNode(named.Child, candidate, mode, $"{nodePath}{PathSeparator}{NamedStep}", explainMatch);
        return child.Outcome switch
        {
            CheckOutcome.Failed => new NodeCheck(
                CheckOutcome.Failed,
                [Failure(RuleFailureKind.Rule, named.Metadata, nodePath, child.Failures)],
                child.Errors,
                child.IsComplete,
                []),
            CheckOutcome.Passed when explainMatch => child with
            {
                Matches = [Matched(named.Metadata, nodePath, child.Matches)]
            },
            _ => child
        };
    }

    private static NodeCheck CheckAnd<T>(
        AndNode<T> and,
        T candidate,
        DiagnosticMode mode,
        string nodePath,
        bool explainMatch)
    {
        var left = CheckNode(and.Left, candidate, mode, $"{nodePath}{PathSeparator}{LeftStep}", explainMatch);
        if (mode == DiagnosticMode.ShortCircuit && left.Outcome == CheckOutcome.Failed)
        {
            return left with { IsComplete = false };
        }

        var right = CheckNode(and.Right, candidate, mode, $"{nodePath}{PathSeparator}{RightStep}", explainMatch);
        var outcome = left.Outcome == CheckOutcome.Failed || right.Outcome == CheckOutcome.Failed
            ? CheckOutcome.Failed
            : left.Outcome == CheckOutcome.Error || right.Outcome == CheckOutcome.Error
                ? CheckOutcome.Error
                : CheckOutcome.Passed;

        var failures = outcome == CheckOutcome.Failed
            ? FailuresForFailedChildren(left, right)
            : [];

        return new NodeCheck(
            outcome,
            failures,
            [.. left.Errors, .. right.Errors],
            left.IsComplete && right.IsComplete,
            outcome == CheckOutcome.Passed ? [.. left.Matches, .. right.Matches] : []);
    }

    private static NodeCheck CheckOr<T>(
        OrNode<T> or,
        T candidate,
        DiagnosticMode mode,
        string nodePath,
        bool explainMatch)
    {
        var left = CheckNode(or.Left, candidate, mode, $"{nodePath}{PathSeparator}{LeftStep}", explainMatch);
        if (mode == DiagnosticMode.ShortCircuit && left.Outcome == CheckOutcome.Passed)
        {
            return left with { IsComplete = false };
        }

        var right = CheckNode(or.Right, candidate, mode, $"{nodePath}{PathSeparator}{RightStep}", explainMatch);
        var outcome = left.Outcome == CheckOutcome.Passed || right.Outcome == CheckOutcome.Passed
            ? CheckOutcome.Passed
            : left.Outcome == CheckOutcome.Error || right.Outcome == CheckOutcome.Error
                ? CheckOutcome.Error
                : CheckOutcome.Failed;

        IReadOnlyList<RuleFailure> failures = outcome == CheckOutcome.Failed
            ? [new RuleFailure(
                RuleFailureKind.Alternatives,
                Spec.AlternativesRuleId,
                "Any alternative",
                "None of the alternatives matched.",
                null,
                null,
                nodePath,
                EmptyDiagnosticContext.Value,
                [.. Alternatives(or.Left, left), .. Alternatives(or.Right, right)])]
            : [];

        // A failed alternative never contributes matches, so this keeps only the ones that passed.
        return new NodeCheck(
            outcome,
            failures,
            [.. left.Errors, .. right.Errors],
            left.IsComplete && right.IsComplete,
            outcome == CheckOutcome.Passed ? [.. left.Matches, .. right.Matches] : []);
    }

    // Or is associative, so a chain of Ors is one group of alternatives rather than a
    // group per operator. This also keeps long chains within serializer depth limits.
    private static IReadOnlyList<RuleFailure> Alternatives<T>(SpecNode<T> node, NodeCheck check) =>
        node is OrNode<T> ? check.Failures[0].Causes : check.Failures;

    private static NodeCheck CheckNot<T>(
        NotNode<T> not,
        T candidate,
        DiagnosticMode mode,
        string nodePath)
    {
        var child = CheckNode(not.Child, candidate, mode, $"{nodePath}{PathSeparator}{NegatedStep}", explainMatch: true);
        return child.Outcome switch
        {
            CheckOutcome.Passed => new NodeCheck(
                CheckOutcome.Failed,
                [new RuleFailure(
                    RuleFailureKind.Negation,
                    Spec.NegationRuleId,
                    "Not",
                    "Expected the rule not to match.",
                    null,
                    null,
                    nodePath,
                    EmptyDiagnosticContext.Value,
                    child.Matches)],
                child.Errors,
                child.IsComplete,
                []),
            CheckOutcome.Failed => new NodeCheck(
                CheckOutcome.Passed,
                [],
                child.Errors,
                child.IsComplete,
                child.Failures),
            _ => child
        };
    }

    // The failure code and message describe the rule not matching, so they are not reused here.
    private static RuleFailure Matched(
        RuleDescriptor metadata,
        string nodePath,
        IReadOnlyList<RuleFailure>? causes = null) => new(
            RuleFailureKind.Matched,
            metadata.Id,
            metadata.Name,
            $"{metadata.Name} matched.",
            null,
            metadata.Path,
            nodePath,
            metadata.Context,
            causes ?? []);

    private static readonly RuleDescriptor AlwaysDescriptor =
        new(Spec.AlwaysRuleId, "Always", null, null, null);

    private static readonly RuleDescriptor NeverDescriptor =
        new(Spec.NeverRuleId, "Never", "The rule never matches.", null, null);

    private static RuleFailure Failure(
        RuleFailureKind kind,
        RuleDescriptor metadata,
        string nodePath,
        IReadOnlyList<RuleFailure>? causes = null) => new(
            kind,
            metadata.Id,
            metadata.Name,
            metadata.Failure ?? $"{metadata.Name} did not match.",
            metadata.Code,
            metadata.Path,
            nodePath,
            metadata.Context,
            causes ?? []);

    private static IReadOnlyList<RuleFailure> FailuresForFailedChildren(
        NodeCheck left,
        NodeCheck right)
    {
        var failures = new List<RuleFailure>();
        if (left.Outcome == CheckOutcome.Failed)
        {
            failures.AddRange(left.Failures);
        }

        if (right.Outcome == CheckOutcome.Failed)
        {
            failures.AddRange(right.Failures);
        }

        return failures;
    }

    private sealed record NodeCheck(
        CheckOutcome Outcome,
        IReadOnlyList<RuleFailure> Failures,
        IReadOnlyList<EvaluationError> Errors,
        bool IsComplete,
        IReadOnlyList<RuleFailure> Matches)
    {
        public static NodeCheck Passed { get; } = new(CheckOutcome.Passed, [], [], true, []);

        public static NodeCheck PassedBecause(RuleFailure match) =>
            new(CheckOutcome.Passed, [], [], true, [match]);

        public static NodeCheck Failed(RuleFailure failure) =>
            new(CheckOutcome.Failed, [failure], [], true, []);

        public static NodeCheck Error(EvaluationError error) =>
            new(CheckOutcome.Error, [], [error], true, []);
    }

    private static class EmptyDiagnosticContext
    {
        public static readonly IReadOnlyDictionary<string, object?> Value =
            new System.Collections.ObjectModel.ReadOnlyDictionary<string, object?>(
                new Dictionary<string, object?>());
    }
}

internal static class SpecRenderer
{
    public static string Render<T>(SpecNode<T> node) => Render(node, parentPrecedence: 0);

    private static string Render<T>(SpecNode<T> node, int parentPrecedence)
    {
        var precedence = Precedence(node);
        var text = node switch
        {
            AlwaysNode<T> => "Always",
            NeverNode<T> => "Never",
            LeafNode<T> leaf => leaf.Metadata.Name,
            NamedNode<T> named => named.Metadata.Name,
            AndNode<T> and =>
                $"{Render(and.Left, precedence)} AND {Render(and.Right, precedence)}",
            OrNode<T> or =>
                $"{Render(or.Left, precedence)} OR {Render(or.Right, precedence)}",
            NotNode<T> not => $"NOT {Render(not.Child, precedence)}",
            _ => throw new UnreachableException($"Unknown specification node: {node.GetType().Name}.")
        };

        return precedence < parentPrecedence ? $"({text})" : text;
    }

    private static int Precedence<T>(SpecNode<T> node) => node switch
    {
        OrNode<T> => 1,
        AndNode<T> => 2,
        NotNode<T> => 3,
        _ => 4
    };
}

/// <summary>Negation for a connector, so that a chain reads <c>a.And.Not.b</c>.</summary>
public static class SpecConnectorExtensions
{
    extension<T>(SpecConnector<T> connector)
    {
        /// <summary>Negates the rule that follows before the connector composes it.</summary>
        public SpecConnector<T> Not => right =>
        {
            ArgumentNullException.ThrowIfNull(right);

            return connector(right.Negated);
        };
    }
}
