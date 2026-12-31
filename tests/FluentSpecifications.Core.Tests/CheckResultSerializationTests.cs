using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Xunit;

namespace FluentSpecifications.Core.Tests;

public sealed partial class CheckResultSerializationTests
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
        var rule = Paid.Or(Broken).Named("order.settled", "Settled").And.Not(Archived);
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
    public void Evaluation_errors_are_compared_by_their_data_and_not_by_the_exception()
    {
        var error = Assert.Single(Broken.Check(new Order()).Errors);
        var again = Assert.Single(Broken.Check(new Order()).Errors);
        var restored = JsonSerializer.Deserialize<EvaluationError>(JsonSerializer.Serialize(error))!;

        Assert.NotSame(error.Exception, again.Exception);
        Assert.Equal(error, again);
        Assert.Equal(error.GetHashCode(), again.GetHashCode());
        Assert.Equal(error, restored);
        Assert.Equal(error.GetHashCode(), restored.GetHashCode());
        Assert.NotEqual(error, error with { RuleId = "order.other" });
        Assert.NotEqual(error, error with { Name = "Other" });
        Assert.NotEqual(error, error with { NodePath = "$.left" });
        Assert.NotEqual(error, error with { ExceptionType = "Other" });
        Assert.NotEqual(error, error with { ExceptionMessage = "other" });
    }

    public static TheoryData<Type, string> RequiredMembers => new()
    {
        { typeof(CheckResult), nameof(CheckResult.Outcome) },
        { typeof(CheckResult), nameof(CheckResult.Failures) },
        { typeof(CheckResult), nameof(CheckResult.Errors) },
        { typeof(CheckResult), nameof(CheckResult.IsComplete) },
        { typeof(RuleFailure), nameof(RuleFailure.Kind) },
        { typeof(RuleFailure), nameof(RuleFailure.RuleId) },
        { typeof(RuleFailure), nameof(RuleFailure.Name) },
        { typeof(RuleFailure), nameof(RuleFailure.Message) },
        { typeof(RuleFailure), nameof(RuleFailure.NodePath) },
        { typeof(RuleFailure), nameof(RuleFailure.Context) },
        { typeof(RuleFailure), nameof(RuleFailure.Causes) },
        { typeof(EvaluationError), nameof(EvaluationError.RuleId) },
        { typeof(EvaluationError), nameof(EvaluationError.Name) },
        { typeof(EvaluationError), nameof(EvaluationError.NodePath) },
        { typeof(EvaluationError), nameof(EvaluationError.ExceptionType) },
        { typeof(EvaluationError), nameof(EvaluationError.ExceptionMessage) },
        { typeof(TranslationError), nameof(TranslationError.Code) },
        { typeof(TranslationError), nameof(TranslationError.Message) },
        { typeof(TranslationError), nameof(TranslationError.NodePath) }
    };

    [Theory]
    [MemberData(nameof(RequiredMembers))]
    public void A_missing_null_or_wrongly_typed_required_member_is_rejected(Type type, string member)
    {
        var missing = Payload(type);
        Assert.True(missing.Remove(member));
        var isNull = Payload(type);
        isNull[member] = null;
        var wrongType = Payload(type);
        wrongType[member] = new JsonArray(new JsonArray());

        Assert.NotNull(Payload(type).Deserialize(type));
        foreach (var malformed in new[] { missing, isNull, wrongType })
        {
            var exception = Assert.Throws<JsonException>(() => malformed.Deserialize(type));
            Assert.Contains(member, exception.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(typeof(CheckResult), nameof(CheckResult.Failures))]
    [InlineData(typeof(CheckResult), nameof(CheckResult.Errors))]
    [InlineData(typeof(RuleFailure), nameof(RuleFailure.Causes))]
    public void A_null_element_in_a_collection_is_rejected(Type type, string member)
    {
        var payload = Payload(type);
        payload[member] = new JsonArray((JsonNode?)null);

        var exception = Assert.Throws<JsonException>(() => payload.Deserialize(type));
        Assert.Contains(member, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Malformed_causes_are_rejected_at_every_level()
    {
        var json = JsonSerializer.Serialize(Paid.Not.Check(new Order(Paid: true)))
            .Replace("\"Causes\":[]", "\"Causes\":null", StringComparison.Ordinal);

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<CheckResult>(json));
    }

    [Fact]
    public void The_optional_members_may_be_missing()
    {
        var failure = Payload(typeof(RuleFailure));
        Assert.True(failure.Remove(nameof(RuleFailure.Code)));
        Assert.True(failure.Remove(nameof(RuleFailure.Path)));
        var error = Payload(typeof(TranslationError));
        Assert.True(error.Remove(nameof(TranslationError.RuleId)));

        Assert.Null(failure.Deserialize<RuleFailure>()!.Code);
        Assert.Null(error.Deserialize<TranslationError>()!.RuleId);
    }

    [Fact]
    public void Results_round_trip_through_a_source_generated_context_in_another_assembly()
    {
        var context = DiagnosticJsonContext.Default;
        var result = Paid.And(Broken).Check(new Order());
        var translation = new TranslationError("code", "Message", "$");

        var json = JsonSerializer.Serialize(result, context.CheckResult);
        var restored = JsonSerializer.Deserialize(json, context.CheckResult)!;

        Assert.Equal(json, JsonSerializer.Serialize(restored, context.CheckResult));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("{}", context.CheckResult));
        Assert.Equal(translation, JsonSerializer.Deserialize(
            JsonSerializer.Serialize(translation, context.TranslationError),
            context.TranslationError));
    }

    [Fact]
    public void Named_nesting_beyond_the_default_depth_needs_a_larger_MaxDepth()
    {
        const int deepestByDefault = 30;
        var deeper = NestedNames(deepestByDefault + 1);
        var options = new JsonSerializerOptions { MaxDepth = 256 };

        Assert.Single(RoundTrip(NestedNames(deepestByDefault)).Failures);
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(deeper));
        var json = JsonSerializer.Serialize(deeper, options);
        Assert.Equal(json, JsonSerializer.Serialize(
            JsonSerializer.Deserialize<CheckResult>(json, options),
            options));

        static CheckResult NestedNames(int levels) => Enumerable
            .Range(1, levels - 1)
            .Aggregate(Paid, (rule, level) => rule.Named($"order.level-{level}", "Level"))
            .Check(new Order());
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

    private static JsonObject Payload(Type type)
    {
        object value =
            type == typeof(CheckResult) ? Paid.Check(new Order()) :
            type == typeof(RuleFailure) ? Paid.Check(new Order()).Failures[0] :
            type == typeof(EvaluationError) ? Broken.Check(new Order()).Errors[0] :
            new TranslationError("code", "Message", "$", "order.paid");
        return JsonSerializer.SerializeToNode(value, type)!.AsObject();
    }

    private static CheckResult RoundTrip(CheckResult result) =>
        JsonSerializer.Deserialize<CheckResult>(JsonSerializer.Serialize(result))!;

    private static JsonElement Element(IReadOnlyDictionary<string, object?> context, string key) =>
        Assert.IsType<JsonElement>(context[key]);

    private static bool Throw() => throw new InvalidOperationException(ErrorMessage);

    private sealed record Order(bool Paid = false, bool Archived = false);

    [JsonSerializable(typeof(CheckResult))]
    [JsonSerializable(typeof(TranslationError))]
    [JsonSerializable(typeof(int))]
    [JsonSerializable(typeof(JsonElement))]
    private sealed partial class DiagnosticJsonContext : JsonSerializerContext;
}
