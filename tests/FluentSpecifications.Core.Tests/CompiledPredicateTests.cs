using System.Linq.Expressions;
using System.Runtime;
using Xunit;

namespace FluentSpecifications.Core.Tests;

// A rule property builds a new expression tree every time it is read. Compiling that
// tree costs tens of microseconds, so a rule with the same shape reuses the compiled
// form, and only the values it captured are read again.
public sealed class CompiledPredicateTests
{
    private const int Reads = 200;

    // The runtime compiles a few methods of its own while the test runs.
    private const int IncidentalCompilations = 20;

    private static readonly Order SmallPaidOrder = new(Paid: true, TotalCents: 500);

    private static Spec<Order> Paid =>
        Spec.For<Order>("order.paid", order => order.Paid);

    private static Spec<Order> Addressed =>
        Spec.For<Order>("order.addressed", order => order.HasAddress);

    private static Spec<Order> WorthAtLeast(int minimumCents) =>
        Spec.For<Order>("order.worth-at-least", order => order.TotalCents >= minimumCents);

    private static Spec<Order> CanShip =>
        Paid.And.Not(Addressed).Named("order.can-ship", "Can ship");

    [Fact]
    public void A_rule_property_read_again_does_not_compile_its_predicate_again()
    {
        Assert.True(Paid.Matches(SmallPaidOrder));

        var compilations = CompilationsDuring(() =>
        {
            for (var read = 0; read < Reads; read++)
            {
                Assert.True(Paid.Matches(SmallPaidOrder));
            }
        });

        Assert.InRange(compilations, 0, IncidentalCompilations);
    }

    [Fact]
    public void A_composite_rule_property_read_again_does_not_compile_its_rules_again()
    {
        Assert.True(CanShip.Matches(SmallPaidOrder));

        var compilations = CompilationsDuring(() =>
        {
            for (var read = 0; read < Reads; read++)
            {
                Assert.True(CanShip.Matches(SmallPaidOrder));
            }
        });

        Assert.InRange(compilations, 0, IncidentalCompilations);
    }

    [Fact]
    public void A_parameterized_rule_called_again_does_not_compile_its_predicate_again()
    {
        Assert.True(WorthAtLeast(1).Matches(SmallPaidOrder));

        var compilations = CompilationsDuring(() =>
        {
            for (var minimumCents = 0; minimumCents < Reads; minimumCents++)
            {
                Assert.True(WorthAtLeast(minimumCents).Matches(SmallPaidOrder));
            }
        });

        Assert.InRange(compilations, 0, IncidentalCompilations);
    }

    [Fact]
    public void A_parameterized_rule_evaluates_the_argument_of_each_call()
    {
        Assert.True(WorthAtLeast(500).Matches(SmallPaidOrder));
        Assert.False(WorthAtLeast(501).Matches(SmallPaidOrder));
        Assert.True(WorthAtLeast(499).Matches(SmallPaidOrder));
    }

    [Fact]
    public void Rules_that_differ_only_in_the_member_they_read_stay_distinct()
    {
        Assert.True(Paid.Matches(SmallPaidOrder));
        Assert.False(Addressed.Matches(SmallPaidOrder));
    }

    [Fact]
    public void Rules_that_differ_only_in_a_literal_stay_distinct()
    {
        var atLeast500 = Spec.For<Order>("order.at-least-500", "At least 500", order => order.TotalCents >= 500);
        var atLeast501 = Spec.For<Order>("order.at-least-501", "At least 501", order => order.TotalCents >= 501);

        Assert.True(atLeast500.Matches(SmallPaidOrder));
        Assert.False(atLeast501.Matches(SmallPaidOrder));
    }

    [Fact]
    public void Rules_that_differ_only_in_a_text_literal_stay_distinct()
    {
        var order = new Order(Reference: "A-1");
        var isA1 = Spec.For<Order>("order.is-a1", "Is A-1", candidate => candidate.Reference == "A-1");
        var isB2 = Spec.For<Order>("order.is-b2", "Is B-2", candidate => candidate.Reference == "B-2");

        Assert.True(isA1.Matches(order));
        Assert.False(isB2.Matches(order));
    }

    [Fact]
    public void Rules_that_differ_only_in_the_sign_of_zero_stay_distinct()
    {
        var order = new Order(Weight: 1d);
        var dividedByZero = Spec.For<Order>(
            "order.positive-infinity",
            "Positive infinity",
            candidate => candidate.Weight / 0d > 0d);
        var dividedByNegativeZero = Spec.For<Order>(
            "order.negative-infinity",
            "Negative infinity",
            candidate => candidate.Weight / -0d > 0d);

        Assert.True(dividedByZero.Matches(order));
        Assert.False(dividedByNegativeZero.Matches(order));
    }

    [Fact]
    public void A_captured_variable_is_read_when_the_rule_is_evaluated()
    {
        var minimumCents = 400;
        var rule = Spec.For<Order>("order.minimum", "Minimum", order => order.TotalCents >= minimumCents);
        Assert.True(rule.Matches(SmallPaidOrder));

        minimumCents = 600;

        Assert.False(rule.Matches(SmallPaidOrder));
    }

    [Fact]
    public void Each_rule_keeps_the_object_it_captured()
    {
        var first = HasLineOver(new Threshold(Quantity: 1));
        var second = HasLineOver(new Threshold(Quantity: 5));
        var order = new Order(Lines: [new Line(Quantity: 3)]);

        Assert.True(first.Matches(order));
        Assert.False(second.Matches(order));
    }

    [Fact]
    public void Rules_with_nested_lambdas_over_different_parameters_stay_distinct()
    {
        var order = new Order(TotalCents: 2, Lines: [new Line(Quantity: 3)]);
        var anyLineOverTotal = Spec.For<Order>(
            "order.any-line-over-total",
            "Any line over total",
            candidate => candidate.Lines.Any(line => line.Quantity > candidate.TotalCents));
        var anyLineOverItself = Spec.For<Order>(
            "order.any-line-over-itself",
            "Any line over itself",
            candidate => candidate.Lines.Any(line => line.Quantity > line.Quantity));

        Assert.True(anyLineOverTotal.Matches(order));
        Assert.False(anyLineOverItself.Matches(order));
    }

    [Fact]
    public void A_rule_with_two_constants_is_not_confused_with_an_earlier_rule_that_used_one_constant_twice()
    {
        var candidate = new Range(Low: 50m, High: 200m);
        var bound = Expression.Constant(10m);
        var oneConstantTwice = Spec.For(
            "range.around-ten",
            "Around ten",
            Between<Range>(nameof(Range.Low), bound, nameof(Range.High), bound));
        var twoConstants = Spec.For(
            "range.one-to-hundred",
            "One to hundred",
            Between<Range>(nameof(Range.Low), Expression.Constant(1m), nameof(Range.High), Expression.Constant(100m)));

        Assert.False(oneConstantTwice.Matches(candidate));

        Assert.False(twoConstants.Matches(candidate));
        Assert.True(twoConstants.Matches(new Range(Low: 0.5m, High: 150m)));
    }

    [Fact]
    public void A_rule_that_uses_one_constant_twice_is_not_confused_with_an_earlier_rule_with_two_constants()
    {
        var candidate = new Span(Start: 5m, End: 20m);
        var bound = Expression.Constant(10m);
        var twoConstants = Spec.For(
            "span.one-to-hundred",
            "One to hundred",
            Between<Span>(nameof(Span.Start), Expression.Constant(1m), nameof(Span.End), Expression.Constant(100m)));
        var oneConstantTwice = Spec.For(
            "span.around-ten",
            "Around ten",
            Between<Span>(nameof(Span.Start), bound, nameof(Span.End), bound));

        Assert.False(twoConstants.Matches(candidate));

        Assert.True(oneConstantTwice.Matches(candidate));
        Assert.False(oneConstantTwice.Matches(new Span(Start: 11m, End: 20m)));
    }

    [Fact]
    public void A_rule_that_compares_text_by_reference_keeps_its_own_instance()
    {
        var first = new string('a', 3);
        var second = new string('a', 3);
        var isFirst = Spec.For("label.is-first", "Is first", SameInstanceAs(first));
        var isSecond = Spec.For("label.is-second", "Is second", SameInstanceAs(second));

        Assert.True(isFirst.Matches(new Label(first)));

        Assert.True(isSecond.Matches(new Label(second)));
        Assert.False(isSecond.Matches(new Label(first)));
    }

    [Fact]
    public void A_rule_built_from_a_shape_that_is_not_reused_still_evaluates()
    {
        var order = Expression.Parameter(typeof(Order));
        var block = Expression.Block(Expression.Property(order, nameof(Order.Paid)));
        var rule = Spec.For("order.block", "Block", Expression.Lambda<Func<Order, bool>>(block, order));

        Assert.True(rule.Matches(SmallPaidOrder));
        Assert.False(rule.Matches(new Order()));
    }

    [Fact]
    public void A_rule_keeps_the_predicate_it_was_defined_with()
    {
        Expression<Func<Order, bool>> predicate = order => order.Paid;

        var rule = Spec.For("order.paid", "Paid", predicate);

        Assert.Same(predicate, rule.Accept(new PredicateOfLeaf()));
    }

    // candidate => candidate.[lowMember] <= low && candidate.[highMember] >= high
    private static Expression<Func<T, bool>> Between<T>(
        string lowMember,
        ConstantExpression low,
        string highMember,
        ConstantExpression high)
    {
        var candidate = Expression.Parameter(typeof(T));
        return Expression.Lambda<Func<T, bool>>(
            Expression.AndAlso(
                Expression.LessThanOrEqual(Expression.Property(candidate, lowMember), low),
                Expression.GreaterThanOrEqual(Expression.Property(candidate, highMember), high)),
            candidate);
    }

    private static Expression<Func<Label, bool>> SameInstanceAs(string text)
    {
        var candidate = Expression.Parameter(typeof(Label));
        return Expression.Lambda<Func<Label, bool>>(
            Expression.ReferenceEqual(
                Expression.Property(candidate, nameof(Label.Text)),
                Expression.Constant(text)),
            candidate);
    }

    private static Spec<Order> HasLineOver(Threshold threshold) =>
        Spec.For<Order>(
            "order.has-line-over",
            order => order.Lines.Any(line => line.Quantity > threshold.Quantity));

    // Compiling an expression tree makes a method that the runtime compiles in turn
    // the first time it runs, on the thread that runs it.
    private static long CompilationsDuring(Action action)
    {
        var before = JitInfo.GetCompiledMethodCount(currentThread: true);
        action();
        return JitInfo.GetCompiledMethodCount(currentThread: true) - before;
    }

    private sealed class PredicateOfLeaf : ISpecVisitor<Order, Expression<Func<Order, bool>>?>
    {
        public Expression<Func<Order, bool>>? VisitAlways() => null;

        public Expression<Func<Order, bool>>? VisitNever() => null;

        public Expression<Func<Order, bool>>? VisitLeaf(
            RuleDescriptor rule,
            Expression<Func<Order, bool>> predicate) => predicate;

        public Expression<Func<Order, bool>>? VisitNamed(RuleDescriptor rule, Spec<Order> child) => null;

        public Expression<Func<Order, bool>>? VisitAnd(Spec<Order> left, Spec<Order> right) => null;

        public Expression<Func<Order, bool>>? VisitOr(Spec<Order> left, Spec<Order> right) => null;

        public Expression<Func<Order, bool>>? VisitNot(Spec<Order> child) => null;
    }

    private sealed record Range(decimal Low, decimal High);

    private sealed record Span(decimal Start, decimal End);

    private sealed class Label(string text)
    {
        public string Text { get; } = text;
    }

    private sealed record Threshold(int Quantity);

    private sealed record Line(int Quantity);

    private sealed record Order(
        bool Paid = false,
        bool HasAddress = false,
        int TotalCents = 0,
        double Weight = 0d,
        string Reference = "",
        IReadOnlyList<Line>? Lines = null)
    {
        public IReadOnlyList<Line> Lines { get; } = Lines ?? [];
    }
}
