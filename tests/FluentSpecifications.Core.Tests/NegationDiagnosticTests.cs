using System.Linq.Expressions;
using Xunit;

namespace FluentSpecifications.Core.Tests;

public sealed class NegationDiagnosticTests
{
    private const string PaidFailure = "Payment has not been received.";
    private const string PaidCode = "payment-required";
    private const string PaidPath = "PaymentStatus";
    private const string ArchivedContextKey = "policy";
    private const string ArchivedContextValue = "retention";

    private static readonly Spec<Order> Paid = Spec.Define<Order>(
        "order.paid",
        "Paid",
        order => order.Paid,
        failure: PaidFailure,
        code: PaidCode,
        path: PaidPath);

    private static readonly Spec<Order> Archived = Spec.Define<Order>(
        "order.archived",
        "Archived",
        order => order.Archived,
        context: new Dictionary<string, object?> { [ArchivedContextKey] = ArchivedContextValue });

    private static readonly Spec<Order> Flagged = Rule("flagged", order => order.Flagged);

    [Fact]
    public void Failed_negation_identifies_the_negated_rule_as_its_cause()
    {
        var rule = Paid.And.Not(Archived);

        var result = rule.Check(new Order(Paid: true, Archived: true));

        var negation = Assert.Single(result.Failures);
        Assert.Equal(Spec.NegationRuleId, negation.RuleId);
        Assert.Equal(RuleFailureKind.Negation, negation.Kind);
        var negated = Assert.Single(negation.Causes);
        Assert.Equal(RuleFailureKind.Matched, negated.Kind);
        Assert.Equal("order.archived", negated.RuleId);
        Assert.Equal("Archived", negated.Name);
        Assert.Equal("Archived matched.", negated.Message);
        Assert.Equal("$.right.not", negated.NodePath);
        Assert.Equal(ArchivedContextValue, negated.Context[ArchivedContextKey]);
    }

    [Fact]
    public void A_negated_rule_does_not_carry_the_code_or_message_of_its_positive_failure()
    {
        var negation = Assert.Single(Paid.Not.Check(new Order(Paid: true)).Failures);

        var negated = Assert.Single(negation.Causes);
        Assert.Null(negated.Code);
        Assert.Equal(PaidPath, negated.Path);
        Assert.NotEqual(PaidFailure, negated.Message);
    }

    [Fact]
    public void A_negated_named_composite_is_identified_by_its_own_name_with_its_reasons()
    {
        var closed = Paid.And(Archived).Named("order.closed", "Closed", "The order is open.");

        var negation = Assert.Single(closed.Not.Check(new Order(Paid: true, Archived: true)).Failures);

        var negated = Assert.Single(negation.Causes);
        Assert.Equal("order.closed", negated.RuleId);
        Assert.Equal("$.not", negated.NodePath);
        Assert.Equal(["order.paid", "order.archived"], negated.Causes.Select(cause => cause.RuleId));
        Assert.Equal(
            ["$.not.rule.left", "$.not.rule.right"],
            negated.Causes.Select(cause => cause.NodePath));
    }

    [Fact]
    public void A_negated_conjunction_reports_every_rule_that_matched()
    {
        var negation = Assert.Single(
            Paid.And(Archived).Not.Check(new Order(Paid: true, Archived: true)).Failures);

        Assert.Equal(["order.paid", "order.archived"], negation.Causes.Select(cause => cause.RuleId));
    }

    [Fact]
    public void A_negated_disjunction_reports_only_the_alternatives_that_matched()
    {
        var negation = Assert.Single(
            Paid.Or(Archived).Or(Flagged).Not
                .Check(new Order(Archived: true, Flagged: true))
                .Failures);

        Assert.Equal(["order.archived", "order.flagged"], negation.Causes.Select(cause => cause.RuleId));
    }

    [Fact]
    public void Or_not_keeps_the_negated_rule_inside_its_alternative()
    {
        var alternatives = Assert.Single(
            Paid.Or.Not(Archived).Check(new Order(Archived: true)).Failures);

        Assert.Equal(RuleFailureKind.Alternatives, alternatives.Kind);
        var negation = alternatives.Causes[1];
        Assert.Equal(Spec.NegationRuleId, negation.RuleId);
        Assert.Equal("order.archived", Assert.Single(negation.Causes).RuleId);
    }

    [Fact]
    public void A_double_negation_is_explained_by_the_ordinary_failure_of_the_rule()
    {
        // And.Not over an already negated rule keeps both negations in the tree.
        var rule = Flagged.And.Not(Paid.Not);

        var negation = Assert.Single(rule.Check(new Order(Flagged: true)).Failures);

        var paid = Assert.Single(negation.Causes);
        Assert.Equal(RuleFailureKind.Rule, paid.Kind);
        Assert.Equal("order.paid", paid.RuleId);
        Assert.Equal(PaidFailure, paid.Message);
        Assert.Equal(PaidCode, paid.Code);
        Assert.Equal("$.right.not.not", paid.NodePath);
    }

    [Fact]
    public void A_nested_negation_explains_both_what_matched_and_what_did_not()
    {
        var rule = Archived.And(Paid.Not).Not;

        var negation = Assert.Single(rule.Check(new Order(Archived: true)).Failures);

        Assert.Equal(
            [(RuleFailureKind.Matched, "order.archived"), (RuleFailureKind.Rule, "order.paid")],
            negation.Causes.Select(cause => (cause.Kind, cause.RuleId)));
    }

    [Fact]
    public void A_negated_constant_is_identified()
    {
        var negation = Assert.Single(
            Paid.And.Not(Spec.Always<Order>()).Check(new Order(Paid: true)).Failures);

        Assert.Equal(Spec.AlwaysRuleId, Assert.Single(negation.Causes).RuleId);
    }

    [Fact]
    public void Short_circuit_diagnostics_report_the_alternative_that_decided_the_negation()
    {
        var probe = new EvaluationProbe();
        var unevaluated = Rule("probe", order => probe.Return(true));

        var result = Archived.Or(unevaluated).Not.Check(new Order(Archived: true), CheckOptions.ShortCircuit);

        Assert.False(probe.WasEvaluated);
        Assert.False(result.IsComplete);
        var negation = Assert.Single(result.Failures);
        Assert.Equal("order.archived", Assert.Single(negation.Causes).RuleId);
    }

    [Fact]
    public void A_passing_negation_reports_no_failures()
    {
        var result = Paid.And.Not(Archived).Check(new Order(Paid: true));

        Assert.True(result.Passed);
        Assert.Empty(result.Failures);
    }

    private static Spec<Order> Rule(string id, Expression<Func<Order, bool>> predicate) =>
        Spec.Define($"order.{id}", id, predicate);

    private sealed class EvaluationProbe
    {
        public bool WasEvaluated { get; private set; }

        public bool Return(bool result)
        {
            WasEvaluated = true;
            return result;
        }
    }

    private sealed record Order(bool Paid = false, bool Archived = false, bool Flagged = false);
}
