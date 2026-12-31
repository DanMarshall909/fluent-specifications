using System.Linq.Expressions;
using Xunit;

namespace FluentSpecifications.Core.Tests;

// A chain this long overflowed the stack when each rule was evaluated one call deeper
// than the last. The rules are reused so that the chain costs one compilation each.
public sealed class DeepChainTests
{
    private const int VeryManyRules = 100_000;
    private const string RootPath = "$";
    private const string LeftStep = ".left";
    private const string RightStep = ".right";
    private const string BoomMessage = "boom";

    private static readonly Spec<Order> Paid = Rule("paid", order => order.Paid);
    private static readonly Spec<Order> Addressed = Rule("addressed", order => order.HasAddress);
    private static readonly Spec<Order> Broken = Rule("broken", _ => Probe.Throw());

    private static readonly Order PaidOrder = new(Paid: true);
    private static readonly Order UnpaidOrder = new();

    [Fact]
    public void Matches_evaluates_every_rule_of_a_very_long_chain()
    {
        var all = Spec.AllOf(Repeated(Paid));

        Assert.True(all.Matches(PaidOrder));
        Assert.False(all.Matches(UnpaidOrder));
    }

    [Fact]
    public void Matches_finds_the_one_failing_rule_at_the_end_of_a_very_long_chain()
    {
        var all = Spec.AllOf(Repeated(Paid).Append(Addressed));

        Assert.False(all.Matches(PaidOrder));
        Assert.True(all.Matches(new Order(Paid: true, HasAddress: true)));
    }

    [Fact]
    public void Matches_evaluates_a_very_long_chain_of_alternatives()
    {
        var any = Spec.AnyOf(Repeated(Paid).Append(Addressed));

        Assert.True(any.Matches(new Order(HasAddress: true)));
        Assert.False(any.Matches(UnpaidOrder));
    }

    [Fact]
    public void Matches_evaluates_a_very_long_chain_nested_to_the_right()
    {
        var all = NestedToTheRight(Repeated(Paid).Append(Addressed));

        Assert.False(all.Matches(PaidOrder));
        Assert.True(all.Matches(new Order(Paid: true, HasAddress: true)));
    }

    [Fact]
    public void Matches_evaluates_a_rule_named_very_many_times()
    {
        var named = Paid;
        for (var index = 0; index < VeryManyRules; index++)
        {
            named = named.Named("order.wrapped", "Wrapped");
        }

        Assert.True(named.Matches(PaidOrder));
        Assert.False(named.Matches(UnpaidOrder));
    }

    [Fact]
    public void Matches_reports_the_path_of_a_broken_rule_at_the_bottom_of_a_very_long_chain()
    {
        var all = Spec.AllOf(Repeated(Paid).Prepend(Broken));

        var exception = Assert.Throws<SpecificationEvaluationException>(() => all.Matches(PaidOrder));

        Assert.Equal(RootPath + Steps(LeftStep, VeryManyRules), exception.NodePath);
        Assert.Equal(BoomMessage, exception.InnerException!.Message);
    }

    [Fact]
    public void Check_passes_a_very_long_chain()
    {
        var result = Spec.AllOf(Repeated(Paid)).Check(PaidOrder);

        Assert.Equal(CheckOutcome.Passed, result.Outcome);
        Assert.True(result.IsComplete);
    }

    [Fact]
    public void Check_reports_the_one_failing_rule_at_the_bottom_of_a_very_long_chain()
    {
        var all = Spec.AllOf(Repeated(Paid).Prepend(Addressed));

        var failure = Assert.Single(all.Check(PaidOrder).Failures);

        Assert.Equal(RuleFailureKind.Rule, failure.Kind);
        Assert.Equal(RootPath + Steps(LeftStep, VeryManyRules), failure.NodePath);
    }

    [Fact]
    public void Check_reports_the_failing_rules_of_a_very_long_chain_in_order()
    {
        var all = Spec.AllOf(Repeated(Paid).Append(Addressed).Append(Addressed));

        var failures = all.Check(PaidOrder).Failures;

        Assert.Equal(2, failures.Count);
        Assert.Equal(RootPath + LeftStep + RightStep, failures[0].NodePath);
        Assert.Equal(RootPath + RightStep, failures[1].NodePath);
    }

    [Fact]
    public void Check_stops_a_very_long_chain_at_the_first_failure_when_short_circuiting()
    {
        var all = Spec.AllOf(Repeated(Paid).Prepend(Addressed));

        var result = all.Check(PaidOrder, CheckOptions.ShortCircuit);

        Assert.Equal(CheckOutcome.Failed, result.Outcome);
        Assert.False(result.IsComplete);
        Assert.Single(result.Failures);
    }

    [Fact]
    public void Check_passes_a_very_long_chain_of_alternatives()
    {
        var result = Spec.AnyOf(Repeated(Paid)).Check(PaidOrder);

        Assert.Equal(CheckOutcome.Passed, result.Outcome);
        Assert.Empty(result.Failures);
    }

    [Fact]
    public void Check_passes_a_very_long_chain_nested_to_the_right()
    {
        var all = NestedToTheRight(Repeated(Paid));

        Assert.Equal(CheckOutcome.Passed, all.Check(PaidOrder).Outcome);
    }

    [Fact]
    public void Check_reports_a_broken_rule_at_the_bottom_of_a_very_long_chain_as_an_error()
    {
        var all = Spec.AllOf(Repeated(Paid).Prepend(Broken));

        var result = all.Check(PaidOrder);

        Assert.Equal(CheckOutcome.Error, result.Outcome);
        Assert.Equal(RootPath + Steps(LeftStep, VeryManyRules), Assert.Single(result.Errors).NodePath);
    }

    private static IEnumerable<Spec<Order>> Repeated(Spec<Order> rule) =>
        Enumerable.Repeat(rule, VeryManyRules);

    private static Spec<Order> NestedToTheRight(IEnumerable<Spec<Order>> rules) =>
        rules.Reverse().Aggregate((nested, rule) => rule.And(nested));

    private static string Steps(string step, int count) =>
        string.Concat(Enumerable.Repeat(step, count));

    private static Spec<Order> Rule(string id, Expression<Func<Order, bool>> predicate) =>
        Spec.For($"order.{id}", id, predicate);

    private static class Probe
    {
        public static bool Throw() => throw new InvalidOperationException(BoomMessage);
    }

    private sealed record Order(bool Paid = false, bool HasAddress = false);
}
