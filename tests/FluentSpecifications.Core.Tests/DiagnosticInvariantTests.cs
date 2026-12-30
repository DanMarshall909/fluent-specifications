using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace FluentSpecifications.Core.Tests;

public sealed class DiagnosticInvariantTests
{
    private const int UndefinedEnumValue = 99;

    private static readonly Spec<bool> Rule = Spec.Define<bool>("flag.set", "Set", flag => flag);

    private static readonly Spec<bool> Broken = Spec.Define<bool>("flag.broken", "Broken", flag => Throw());

    private static RuleFailure Failure => Assert.Single(Rule.Check(false).Failures);

    private static EvaluationError Error => Assert.Single(Broken.Check(false).Errors);

    public static TheoryData<CheckOutcome, bool, bool> InconsistentResults => new()
    {
        { CheckOutcome.Passed, true, false },
        { CheckOutcome.Passed, true, true },
        { CheckOutcome.Failed, false, false },
        { CheckOutcome.Failed, false, true },
        { CheckOutcome.Error, false, false },
        { CheckOutcome.Error, true, true },
        { (CheckOutcome)UndefinedEnumValue, false, false }
    };

    public static TheoryData<CheckOutcome, bool, bool> ConsistentResults => new()
    {
        { CheckOutcome.Passed, false, false },
        { CheckOutcome.Passed, false, true },
        { CheckOutcome.Failed, true, false },
        { CheckOutcome.Failed, true, true },
        { CheckOutcome.Error, false, true }
    };

    [Theory]
    [MemberData(nameof(InconsistentResults))]
    public void A_result_whose_outcome_contradicts_its_contents_is_rejected(
        CheckOutcome outcome,
        bool hasFailure,
        bool hasError)
    {
        Assert.ThrowsAny<ArgumentException>(() => Result(outcome, hasFailure, hasError));
        Assert.Throws<JsonException>(() =>
            Json(outcome, hasFailure, hasError).Deserialize<CheckResult>());
    }

    [Theory]
    [MemberData(nameof(ConsistentResults))]
    public void A_result_whose_outcome_agrees_with_its_contents_is_accepted(
        CheckOutcome outcome,
        bool hasFailure,
        bool hasError)
    {
        var restored = Json(outcome, hasFailure, hasError).Deserialize<CheckResult>()!;

        Assert.Equal(outcome, Result(outcome, hasFailure, hasError).Outcome);
        Assert.Equal(outcome, restored.Outcome);
        Assert.Equal(outcome == CheckOutcome.Passed, restored.Passed);
    }

    [Fact]
    public void An_object_initializer_cannot_make_a_result_inconsistent()
    {
        Assert.ThrowsAny<ArgumentException>(() =>
            new CheckResult(CheckOutcome.Passed, [], [], true) { Outcome = CheckOutcome.Failed });
        Assert.ThrowsAny<ArgumentException>(() =>
            new CheckResult(CheckOutcome.Passed, [], [], true) { Failures = [Failure] });
        Assert.ThrowsAny<ArgumentException>(() =>
            new CheckResult(CheckOutcome.Error, [], [Error], true) { Errors = [] });
        Assert.False(new CheckResult(CheckOutcome.Passed, [], [], true) { IsComplete = false }.IsComplete);
    }

    [Fact]
    public void Null_elements_and_members_are_rejected_on_direct_construction()
    {
        Assert.ThrowsAny<ArgumentException>(() => new CheckResult(CheckOutcome.Failed, [null!], [], true));
        Assert.ThrowsAny<ArgumentException>(() => new CheckResult(CheckOutcome.Error, [], [null!], true));
        Assert.ThrowsAny<ArgumentException>(() => new CheckResult(CheckOutcome.Passed, null!, [], true));
        Assert.ThrowsAny<ArgumentException>(() => Failure with { Causes = [null!] });
        Assert.ThrowsAny<ArgumentException>(() => Failure with { Causes = null! });
        Assert.ThrowsAny<ArgumentException>(() => Failure with { Context = null! });
        Assert.ThrowsAny<ArgumentException>(() => Failure with { RuleId = null! });
        Assert.ThrowsAny<ArgumentException>(() => Failure with { Name = null! });
        Assert.ThrowsAny<ArgumentException>(() => Failure with { Message = null! });
        Assert.ThrowsAny<ArgumentException>(() => Failure with { NodePath = null! });
        Assert.ThrowsAny<ArgumentException>(() => Error with { RuleId = null! });
        Assert.ThrowsAny<ArgumentException>(() => Error with { Name = null! });
        Assert.ThrowsAny<ArgumentException>(() => Error with { NodePath = null! });
        Assert.ThrowsAny<ArgumentException>(() => Error with { ExceptionType = null! });
        Assert.ThrowsAny<ArgumentException>(() => Error with { ExceptionMessage = null! });
        Assert.ThrowsAny<ArgumentException>(() =>
            new EvaluationError("rule", null!, "$", "System.Exception", "message"));
    }

    [Fact]
    public void An_undefined_failure_kind_is_rejected()
    {
        var json = JsonSerializer.SerializeToNode(Failure)!.AsObject();
        json[nameof(RuleFailure.Kind)] = UndefinedEnumValue;

        Assert.ThrowsAny<ArgumentException>(() =>
            Failure with { Kind = (RuleFailureKind)UndefinedEnumValue });
        var exception = Assert.Throws<JsonException>(() => json.Deserialize<RuleFailure>());
        Assert.Contains(nameof(RuleFailure.Kind), exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_exception_without_a_message_is_still_reported()
    {
        var rule = Spec.Define<bool>("flag.silent", "Silent", flag => ThrowWithoutMessage());

        var error = Assert.Single(rule.Check(true).Errors);

        Assert.Equal(string.Empty, error.ExceptionMessage);
    }

    private static CheckResult Result(CheckOutcome outcome, bool hasFailure, bool hasError) => new(
        outcome,
        hasFailure ? [Failure] : [],
        hasError ? [Error] : [],
        isComplete: true);

    private static JsonObject Json(CheckOutcome outcome, bool hasFailure, bool hasError) => new()
    {
        [nameof(CheckResult.Outcome)] = (int)outcome,
        [nameof(CheckResult.Failures)] = hasFailure
            ? new JsonArray(JsonSerializer.SerializeToNode(Failure))
            : new JsonArray(),
        [nameof(CheckResult.Errors)] = hasError
            ? new JsonArray(JsonSerializer.SerializeToNode(Error))
            : new JsonArray(),
        [nameof(CheckResult.IsComplete)] = true
    };

    private static bool Throw() => throw new InvalidOperationException("boom");

    private static bool ThrowWithoutMessage() => throw new SilentException();

    private sealed class SilentException : Exception
    {
        public override string Message => null!;
    }
}
