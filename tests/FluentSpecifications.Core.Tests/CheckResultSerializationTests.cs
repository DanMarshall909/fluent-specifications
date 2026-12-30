using System.Text.Json;
using Xunit;

namespace FluentSpecifications.Core.Tests;

public sealed class CheckResultSerializationTests
{
    private const string ContextKey = "minimum";
    private const int ContextValue = 100;
    private const string ErrorMessage = "boom";

    private static readonly Spec<Order> Paid = Spec.Define<Order>(
        "order.paid",
        "Paid",
        order => order.Paid,
        failure: "Payment has not been received.",
        code: "payment-required",
        path: "PaymentStatus",
        context: new Dictionary<string, object?> { [ContextKey] = ContextValue });

    private static readonly Spec<Order> Archived =
        Spec.Define<Order>("order.archived", "Archived", order => order.Archived);

    private static readonly Spec<Order> Broken =
        Spec.Define<Order>("order.broken", "Broken", order => Throw());

    [Fact]
    public void A_result_with_errors_nested_causes_context_and_negation_round_trips()
    {
        var rule = Paid.Or(Broken).Named("order.settled", "Settled").AndNot(Archived);
        var result = rule.Check(new Order(Archived: true));

        var json = JsonSerializer.Serialize(result);
        var restored = JsonSerializer.Deserialize<CheckResult>(json)!;

        Assert.Equal(json, JsonSerializer.Serialize(restored));
        Assert.Equal(CheckOutcome.Failed, restored.Outcome);
        Assert.False(restored.Passed);
        Assert.True(restored.IsComplete);
        var negation = Assert.Single(restored.Failures);
        Assert.Equal(Spec.NegationRuleId, negation.RuleId);
        Assert.Equal("order.archived", Assert.Single(negation.Causes).RuleId);
        var error = Assert.Single(restored.Errors);
        Assert.Equal("order.broken", error.RuleId);
        Assert.Equal(typeof(InvalidOperationException).FullName, error.ExceptionType);
        Assert.Equal(ErrorMessage, error.ExceptionMessage);
        Assert.Null(error.Exception);
    }

    [Fact]
    public void The_original_exception_stays_available_in_process_and_out_of_the_text()
    {
        var error = Assert.Single(Broken.Check(new Order()).Errors);

        Assert.IsType<InvalidOperationException>(error.Exception);
        Assert.Equal(ErrorMessage, error.ExceptionMessage);
        Assert.DoesNotContain(ErrorMessage, error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("TargetSite", JsonSerializer.Serialize(error), StringComparison.Ordinal);
    }

    [Fact]
    public void Context_values_come_back_as_json_elements()
    {
        var context = new Dictionary<string, object?>
        {
            ["number"] = 100m,
            ["text"] = "a",
            ["flag"] = true,
            ["list"] = new[] { 1, 2 },
            ["outcome"] = CheckOutcome.Failed,
            ["nothing"] = null
        };
        var rule = Spec.Define<Order>("order.context", "Context", order => false, context: context);

        var restored = RoundTrip(rule.Check(new Order()));

        var values = Assert.Single(restored.Failures).Context;
        Assert.Equal(100m, Element(values, "number").GetDecimal());
        Assert.Equal("a", Element(values, "text").GetString());
        Assert.True(Element(values, "flag").GetBoolean());
        Assert.Equal(2, Element(values, "list").GetArrayLength());
        Assert.Equal(nameof(CheckOutcome.Failed), Element(values, "outcome").GetString());
        Assert.Null(values["nothing"]);
    }

    [Fact]
    public void Enums_are_written_as_names_and_still_read_from_numbers()
    {
        var json = JsonSerializer.Serialize(Paid.Not.Check(new Order(Paid: true)));

        Assert.Contains("\"Outcome\":\"Failed\"", json, StringComparison.Ordinal);
        Assert.Contains("\"Kind\":\"Negation\"", json, StringComparison.Ordinal);
        Assert.Contains("\"Kind\":\"Matched\"", json, StringComparison.Ordinal);
        Assert.Equal("\"ShortCircuit\"", JsonSerializer.Serialize(DiagnosticMode.ShortCircuit));
        Assert.Equal("\"Descending\"", JsonSerializer.Serialize(SearchSortDirection.Descending));
        Assert.Equal(RuleFailureKind.Alternatives, JsonSerializer.Deserialize<RuleFailureKind>("1"));
    }

    [Fact]
    public void A_payload_without_its_collections_is_rejected_instead_of_read_as_passed()
    {
        Assert.Throws<ArgumentNullException>(() => JsonSerializer.Deserialize<CheckResult>("{}"));
    }

    [Fact]
    public void A_restored_result_cannot_be_mutated_through_its_collections()
    {
        var restored = RoundTrip(Paid.Check(new Order()));

        var failures = Assert.IsAssignableFrom<System.Collections.IList>(restored.Failures);
        Assert.Throws<NotSupportedException>(() => failures.Clear());
    }

    [Fact]
    public void A_long_chain_of_alternatives_is_one_group_and_round_trips()
    {
        const int alternatives = 100;
        var rule = Spec.AnyOf(Enumerable.Range(0, alternatives).Select(index =>
            Spec.Define<Order>($"order.option-{index}", "Option", order => order.Paid)));

        var restored = RoundTrip(rule.Check(new Order()));

        var group = Assert.Single(restored.Failures);
        Assert.Equal(RuleFailureKind.Alternatives, group.Kind);
        Assert.Equal(alternatives, group.Causes.Count);
        Assert.Equal("order.option-99", group.Causes[^1].RuleId);
    }

    [Fact]
    public void Grouping_inside_an_alternative_is_kept()
    {
        var both = Spec.AllOf([Archived.Or(Paid), Paid]).Or(Archived.Named("order.kept", "Kept"));

        var group = Assert.Single(both.Check(new Order()).Failures);

        Assert.Equal(
            [Spec.AlternativesRuleId, "order.paid", "order.kept"],
            group.Causes.Select(cause => cause.RuleId));
    }

    private static CheckResult RoundTrip(CheckResult result) =>
        JsonSerializer.Deserialize<CheckResult>(JsonSerializer.Serialize(result))!;

    private static JsonElement Element(IReadOnlyDictionary<string, object?> context, string key) =>
        Assert.IsType<JsonElement>(context[key]);

    private static bool Throw() => throw new InvalidOperationException(ErrorMessage);

    private sealed record Order(bool Paid = false, bool Archived = false);
}
