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

    /// <summary>
    /// Wraps this rule in a named rule with an ID of its own. Without a name it is named
    /// after the property or method that declares it, as <see cref="Spec.For{T}(string, Expression{Func{T, bool}}, string?, string?, string?, IReadOnlyDictionary{string, object?}?, string)"/>
    /// names a rule: a rule declared by <c>CanShip</c> is named <c>Can ship</c>.
    /// </summary>
    /// <remarks>The compiler supplies <c>declaringMember</c>.</remarks>
    public Spec<T> Named(
        string id,
        string? name = null,
        string? failure = null,
        string? code = null,
        string? path = null,
        IReadOnlyDictionary<string, object?>? context = null,
        [CallerMemberName] string declaringMember = "")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        name ??= RuleName.FromMember(declaringMember);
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

internal enum NodeKind : byte
{
    Always,
    Never,
    Leaf,
    Named,
    And,
    Or,
    Not
}

// Evaluation reads the kind and the children from the base type, which is cheaper
// on the hot path than testing a node against each type in turn.
internal abstract record SpecNode<T>
{
    private protected SpecNode(NodeKind kind, SpecNode<T>? first = null, SpecNode<T>? second = null)
    {
        Kind = kind;
        First = first;
        Second = second;
    }

    public NodeKind Kind { get; }

    /// <summary>The child that is evaluated first, or null for a node without children.</summary>
    public SpecNode<T>? First { get; }

    /// <summary>The right side of an And or an Or.</summary>
    public SpecNode<T>? Second { get; }
}

internal sealed record AlwaysNode<T>() : SpecNode<T>(NodeKind.Always);

internal sealed record NeverNode<T>() : SpecNode<T>(NodeKind.Never);

internal sealed record NamedNode<T>(RuleDescriptor Metadata, SpecNode<T> Child)
    : SpecNode<T>(NodeKind.Named, Child);

internal sealed record LeafNode<T> : SpecNode<T>
{
    // Compiled on first use. Two threads may both compile it, and either result will do.
    private Func<T, bool>? _compiled;

    public LeafNode(RuleDescriptor metadata, Expression<Func<T, bool>> predicate)
        : base(NodeKind.Leaf)
    {
        Metadata = metadata;
        Predicate = predicate;
    }

    public RuleDescriptor Metadata { get; }

    public Expression<Func<T, bool>> Predicate { get; }

    public bool Matches(T candidate) =>
        (_compiled ??= PredicateCompiler.Compile(Predicate))(candidate);
}

internal sealed record AndNode<T>(SpecNode<T> Left, SpecNode<T> Right)
    : SpecNode<T>(NodeKind.And, Left, Right);

internal sealed record OrNode<T>(SpecNode<T> Left, SpecNode<T> Right)
    : SpecNode<T>(NodeKind.Or, Left, Right);

internal sealed record NotNode<T>(SpecNode<T> Child) : SpecNode<T>(NodeKind.Not, Child);

// Evaluation walks the rule tree with its own stack of the nodes it is inside, so
// the depth of a chain is bounded by memory rather than by the thread's call stack.
internal static class SpecEvaluator
{
    private const string RootPath = "$";
    private const string PathSeparator = ".";
    private const string LeftStep = "left";
    private const string RightStep = "right";
    private const string NamedStep = "rule";
    private const string NegatedStep = "not";

    public static bool Matches<T>(SpecNode<T> root, T candidate)
    {
        // Matches is the hot path. Ordinary rules fit in these inline frames, and a
        // deeper chain borrows the thread's spare frames, so evaluating allocates nothing.
        var inlineFrames = default(InlineFrames<T>);
        Span<Frame<T>> frames = inlineFrames;
        Frame<T>[]? borrowed = null;
        var depth = 0;
        var node = root;

        while (true)
        {
            while (node.First is { } child)
            {
                if (depth == frames.Length)
                {
                    frames = borrowed = SpareFrames<T>.Grow(frames, borrowed);
                }

                frames[depth++] = new Frame<T>(node);
                node = child;
            }

            var matched = MatchRule(node, candidate, frames[..depth]);
            SpecNode<T>? next = null;

            while (depth > 0)
            {
                ref var frame = ref frames[depth - 1];
                var enclosing = frame.Node;

                // The right side of an And decides the result only when the left side
                // matched, and the right side of an Or only when the left side did not.
                if (!frame.OnRight &&
                    enclosing.Second is { } right &&
                    (enclosing.Kind == NodeKind.And) == matched)
                {
                    frame.OnRight = true;
                    next = right;
                    break;
                }

                if (enclosing.Kind == NodeKind.Not)
                {
                    matched = !matched;
                }

                depth--;
            }

            if (next is null)
            {
                SpareFrames<T>.Return(borrowed);
                return matched;
            }

            node = next;
        }
    }

    public static CheckResult Check<T>(
        SpecNode<T> node,
        T candidate,
        CheckOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new Checker<T>(candidate, options.Mode).Check(node);
    }

    private static bool MatchRule<T>(SpecNode<T> node, T candidate, ReadOnlySpan<Frame<T>> enclosing)
    {
        switch (node)
        {
            case AlwaysNode<T>:
                return true;
            case NeverNode<T>:
                return false;
            case LeafNode<T> leaf:
                try
                {
                    return leaf.Matches(candidate);
                }
                catch (Exception exception)
                {
                    throw new SpecificationEvaluationException(
                        leaf.Metadata.Id,
                        leaf.Metadata.Name,
                        NodePath(enclosing),
                        exception);
                }

            default:
                throw new UnreachableException($"Unknown specification node: {node.GetType().Name}.");
        }
    }

    // The path is only needed when there is something to report, so it is built
    // from the enclosing nodes then rather than carried through the evaluation.
    private static string NodePath<T>(ReadOnlySpan<Frame<T>> enclosing)
    {
        var path = new StringBuilder(RootPath, RootPath.Length + (enclosing.Length * (RightStep.Length + 1)));
        foreach (var frame in enclosing)
        {
            path.Append(PathSeparator).Append(Step(frame.Node, frame.OnRight));
        }

        return path.ToString();
    }

    private static string Step<T>(SpecNode<T> node, bool onRight) => node.Kind switch
    {
        NodeKind.Named => NamedStep,
        NodeKind.Not => NegatedStep,
        _ => onRight ? RightStep : LeftStep
    };

    /// <summary>A node the evaluation is inside, and which of its sides it is on.</summary>
    private struct Frame<T>(SpecNode<T> node)
    {
        public readonly SpecNode<T> Node = node;

        public bool OnRight;
    }

    [InlineArray(Capacity)]
    private struct InlineFrames<T>
    {
        public const int Capacity = 16;

        private Frame<T> _first;
    }

    /// <summary>
    /// Frames for a chain too deep for the inline ones. Each thread keeps one spare
    /// array, which an evaluation takes while it runs, so a rule that evaluates
    /// another rule on the same thread gets an array of its own.
    /// </summary>
    private static class SpareFrames<T>
    {
        // A very deep chain is rare, so its frames are not worth holding on to.
        private const int LargestKept = 4096;

        [ThreadStatic]
        private static Frame<T>[]? t_spare;

        public static Frame<T>[] Grow(ReadOnlySpan<Frame<T>> frames, Frame<T>[]? borrowed)
        {
            var needed = frames.Length * 2;
            var grown = borrowed is null ? t_spare : null;
            t_spare = null;

            if (grown is null || grown.Length < needed)
            {
                grown = new Frame<T>[needed];
            }

            frames.CopyTo(grown);
            return grown;
        }

        public static void Return(Frame<T>[]? borrowed)
        {
            if (borrowed is null || borrowed.Length > LargestKept)
            {
                return;
            }

            // Cleared so that the spare frames do not keep a rule alive.
            Array.Clear(borrowed);
            t_spare = borrowed;
        }
    }

    /// <summary>A node a diagnostic check is inside, and what it has found so far.</summary>
    private struct CheckFrame<T>(SpecNode<T> node, int start)
    {
        public readonly SpecNode<T> Node = node;

        /// <summary>Where this node's findings start.</summary>
        public readonly int Start = start;

        public bool OnRight;

        /// <summary>Where the right side's findings start.</summary>
        public int RightStart;

        /// <summary>How the left side turned out.</summary>
        public CheckOutcome LeftOutcome;
    }

    /// <summary>
    /// One diagnostic check. Every node leaves its findings at the end of one shared
    /// list: its failures when it failed, and the rules that matched when it passed
    /// beneath a negation. A node's findings are therefore the ones added since it was
    /// entered, and combining two sides never copies what they found.
    /// </summary>
    private sealed class Checker<T>(T candidate, DiagnosticMode mode)
    {
        private const int InitialDepth = 16;

        private readonly List<RuleFailure> _findings = [];
        private readonly List<EvaluationError> _errors = [];
        private CheckFrame<T>[] _frames = new CheckFrame<T>[InitialDepth];
        private int _depth;
        private int _enclosingNegations;
        private bool _isComplete = true;

        // Beneath a negation the rules that matched are the reason for a failure,
        // and so have to be collected as well.
        private bool ExplainsMatches => _enclosingNegations > 0;

        public CheckResult Check(SpecNode<T> root)
        {
            var node = root;

            while (true)
            {
                while (node.First is { } child)
                {
                    Enter(node);
                    node = child;
                }

                var outcome = CheckRule(node);
                SpecNode<T>? next = null;

                while (_depth > 0 && next is null)
                {
                    next = RightSideToCheck(ref _frames[_depth - 1], outcome);
                    if (next is null)
                    {
                        outcome = Leave(outcome);
                    }
                }

                if (next is null)
                {
                    return new CheckResult(
                        outcome,
                        outcome == CheckOutcome.Failed ? _findings : [],
                        _errors,
                        _isComplete);
                }

                node = next;
            }
        }

        private void Enter(SpecNode<T> node)
        {
            if (_depth == _frames.Length)
            {
                Array.Resize(ref _frames, _frames.Length * 2);
            }

            _frames[_depth++] = new CheckFrame<T>(node, _findings.Count);

            if (node.Kind == NodeKind.Not)
            {
                _enclosingNegations++;
            }
        }

        private SpecNode<T>? RightSideToCheck(ref CheckFrame<T> frame, CheckOutcome leftOutcome)
        {
            if (frame.OnRight || frame.Node.Second is not { } right)
            {
                return null;
            }

            // A failed left side decides an And, and a passed one decides an Or.
            var decisive = frame.Node.Kind == NodeKind.And ? CheckOutcome.Failed : CheckOutcome.Passed;

            if (mode == DiagnosticMode.ShortCircuit && leftOutcome == decisive)
            {
                _isComplete = false;
                return null;
            }

            frame.OnRight = true;
            frame.LeftOutcome = leftOutcome;
            frame.RightStart = _findings.Count;
            return right;
        }

        private CheckOutcome CheckRule(SpecNode<T> node)
        {
            switch (node)
            {
                case AlwaysNode<T>:
                    return Passed(AlwaysDescriptor);
                case NeverNode<T>:
                    _findings.Add(Failure(NeverDescriptor, NodePath()));
                    return CheckOutcome.Failed;
                case LeafNode<T> leaf:
                    try
                    {
                        if (leaf.Matches(candidate))
                        {
                            return Passed(leaf.Metadata);
                        }

                        _findings.Add(Failure(leaf.Metadata, NodePath()));
                        return CheckOutcome.Failed;
                    }
                    catch (Exception exception)
                    {
                        _errors.Add(new EvaluationError(
                            leaf.Metadata.Id,
                            leaf.Metadata.Name,
                            NodePath(),
                            exception));
                        return CheckOutcome.Error;
                    }

                default:
                    throw new UnreachableException($"Unknown specification node: {node.GetType().Name}.");
            }
        }

        private CheckOutcome Passed(RuleDescriptor rule)
        {
            if (ExplainsMatches)
            {
                _findings.Add(Matched(rule, NodePath()));
            }

            return CheckOutcome.Passed;
        }

        // Leaves the innermost node, turning what its children found into what it found.
        // The node is left first so that the path names the node rather than its child.
        private CheckOutcome Leave(CheckOutcome outcome)
        {
            var frame = _frames[--_depth];
            _frames[_depth] = default;

            switch (frame.Node)
            {
                case NamedNode<T> named:
                    return LeaveNamed(named, frame.Start, outcome);
                case NotNode<T>:
                    _enclosingNegations--;
                    return LeaveNot(frame.Start, outcome);
                case AndNode<T> when frame.OnRight:
                    return Combine(frame, outcome, decisive: CheckOutcome.Failed, otherwise: CheckOutcome.Passed);
                case OrNode<T> when frame.OnRight:
                    return LeaveOr(frame, outcome);
                default:
                    // An And or Or that stopped after its left side reports that side alone.
                    return outcome;
            }
        }

        private CheckOutcome LeaveNamed(NamedNode<T> named, int start, CheckOutcome outcome)
        {
            if (outcome == CheckOutcome.Failed)
            {
                _findings.Add(Failure(named.Metadata, NodePath(), TakeFindingsFrom(start)));
            }
            else if (outcome == CheckOutcome.Passed && ExplainsMatches)
            {
                _findings.Add(Matched(named.Metadata, NodePath(), TakeFindingsFrom(start)));
            }

            return outcome;
        }

        private CheckOutcome LeaveNot(int start, CheckOutcome outcome)
        {
            switch (outcome)
            {
                case CheckOutcome.Passed:
                    _findings.Add(new RuleFailure(
                        RuleFailureKind.Negation,
                        Spec.NegationRuleId,
                        "Not",
                        "Expected the rule not to match.",
                        null,
                        null,
                        NodePath(),
                        EmptyDiagnosticContext.Value,
                        TakeFindingsFrom(start)));
                    return CheckOutcome.Failed;
                case CheckOutcome.Failed:
                    // What made the rule fail is why its negation matched, which only
                    // an enclosing negation asks about.
                    if (!ExplainsMatches)
                    {
                        DiscardFindings(start, _findings.Count);
                    }

                    return CheckOutcome.Passed;
                default:
                    return outcome;
            }
        }

        private CheckOutcome LeaveOr(CheckFrame<T> frame, CheckOutcome rightOutcome)
        {
            var outcome = Combine(frame, rightOutcome, decisive: CheckOutcome.Passed, otherwise: CheckOutcome.Failed);

            // Or is associative, so a chain of Ors is one group of alternatives rather than a
            // group per operator. An Or inside an Or therefore leaves its alternatives for the
            // outer one to group. This also keeps long chains within serializer depth limits.
            var groupedByParent = _depth > 0 && _frames[_depth - 1].Node.Kind == NodeKind.Or;

            if (outcome == CheckOutcome.Failed && !groupedByParent)
            {
                _findings.Add(new RuleFailure(
                    RuleFailureKind.Alternatives,
                    Spec.AlternativesRuleId,
                    "Any alternative",
                    "None of the alternatives matched.",
                    null,
                    null,
                    NodePath(),
                    EmptyDiagnosticContext.Value,
                    TakeFindingsFrom(frame.Start)));
            }

            return outcome;
        }

        // Combines the two sides of an And or an Or. One side with the decisive outcome
        // decides the node, and then only the findings of such sides are kept: the failures
        // of the failed sides of an And, or the matches of the alternatives that passed.
        private CheckOutcome Combine(
            CheckFrame<T> frame,
            CheckOutcome rightOutcome,
            CheckOutcome decisive,
            CheckOutcome otherwise)
        {
            var leftOutcome = frame.LeftOutcome;

            if (leftOutcome == decisive || rightOutcome == decisive)
            {
                if (rightOutcome != decisive)
                {
                    DiscardFindings(frame.RightStart, _findings.Count);
                }

                if (leftOutcome != decisive)
                {
                    DiscardFindings(frame.Start, frame.RightStart);
                }

                return decisive;
            }

            if (leftOutcome == CheckOutcome.Error || rightOutcome == CheckOutcome.Error)
            {
                DiscardFindings(frame.Start, _findings.Count);
                return CheckOutcome.Error;
            }

            return otherwise;
        }

        private IReadOnlyList<RuleFailure> TakeFindingsFrom(int start)
        {
            if (start == _findings.Count)
            {
                return [];
            }

            var taken = _findings.GetRange(start, _findings.Count - start).AsReadOnly();
            DiscardFindings(start, _findings.Count);
            return taken;
        }

        private void DiscardFindings(int start, int end) => _findings.RemoveRange(start, end - start);

        private string NodePath()
        {
            var path = new StringBuilder(RootPath, RootPath.Length + (_depth * (RightStep.Length + 1)));
            foreach (var frame in _frames.AsSpan(0, _depth))
            {
                path.Append(PathSeparator).Append(Step(frame.Node, frame.OnRight));
            }

            return path.ToString();
        }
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
        RuleDescriptor metadata,
        string nodePath,
        IReadOnlyList<RuleFailure>? causes = null) => new(
            RuleFailureKind.Rule,
            metadata.Id,
            metadata.Name,
            metadata.Failure ?? $"{metadata.Name} did not match.",
            metadata.Code,
            metadata.Path,
            nodePath,
            metadata.Context,
            causes ?? []);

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
