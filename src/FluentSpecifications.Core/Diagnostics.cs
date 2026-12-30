using System.Text;
using System.Text.Json.Serialization;

namespace FluentSpecifications;

/// <summary>The outcome of a diagnostic check.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CheckOutcome>))]
public enum CheckOutcome
{
    Passed,
    Failed,
    Error
}

/// <summary>How much of a rule tree a diagnostic check evaluates.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DiagnosticMode>))]
public enum DiagnosticMode
{
    Complete,
    ShortCircuit
}

/// <summary>Says what a <see cref="RuleFailure"/> describes.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<RuleFailureKind>))]
public enum RuleFailureKind
{
    /// <summary>A rule did not match.</summary>
    Rule,

    /// <summary>None of the alternatives of an Or matched.</summary>
    Alternatives,

    /// <summary>A negated rule matched. The causes say which rules made it match.</summary>
    Negation,

    /// <summary>A rule matched, and that is why the enclosing negation failed.</summary>
    Matched
}

public sealed record CheckOptions(DiagnosticMode Mode)
{
    public static CheckOptions Complete { get; } = new(DiagnosticMode.Complete);

    public static CheckOptions ShortCircuit { get; } = new(DiagnosticMode.ShortCircuit);
}

public sealed record RuleFailure(
    RuleFailureKind Kind,
    string RuleId,
    string Name,
    string Message,
    string? Code,
    string? Path,
    string NodePath,
    IReadOnlyDictionary<string, object?> Context,
    IReadOnlyList<RuleFailure> Causes);

/// <summary>
/// A rule that threw during a diagnostic check.
/// </summary>
/// <param name="RuleId">The ID of the rule that threw.</param>
/// <param name="Name">The display name of the rule.</param>
/// <param name="NodePath">Where the rule sits in the composed specification.</param>
/// <param name="ExceptionType">The full type name of the exception.</param>
/// <param name="ExceptionMessage">
/// The exception message. It is serialized with the error and can contain candidate values,
/// so treat serialized results as sensitive.
/// </param>
[method: JsonConstructor]
public sealed record EvaluationError(
    string RuleId,
    string Name,
    string NodePath,
    string ExceptionType,
    string ExceptionMessage)
{
    /// <summary>
    /// Creates an error for an exception caught in this process.
    /// </summary>
    public EvaluationError(string ruleId, string name, string nodePath, Exception exception)
        : this(
            ruleId,
            name,
            nodePath,
            TypeName(exception),
            exception.Message)
    {
        Exception = exception;
    }

    /// <summary>
    /// The exception itself, or <see langword="null"/> when the error was deserialized.
    /// It is never serialized or printed.
    /// </summary>
    [JsonIgnore]
    public Exception? Exception { get; init; }

    private static string TypeName(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var type = exception.GetType();
        return type.FullName ?? type.Name;
    }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append(
            $"RuleId = {RuleId}, Name = {Name}, NodePath = {NodePath}, ExceptionType = {ExceptionType}");
        return true;
    }
}

/// <summary>
/// The structured result of a diagnostic check. It round-trips through System.Text.Json.
/// </summary>
public sealed class CheckResult
{
    /// <summary>
    /// Creates a result. Applications normally get one from <see cref="Spec{T}.Check"/>;
    /// this constructor exists for serializers and test doubles.
    /// </summary>
    [JsonConstructor]
    public CheckResult(
        CheckOutcome outcome,
        IReadOnlyList<RuleFailure> failures,
        IReadOnlyList<EvaluationError> errors,
        bool isComplete)
    {
        ArgumentNullException.ThrowIfNull(failures);
        ArgumentNullException.ThrowIfNull(errors);

        Outcome = outcome;
        Failures = Array.AsReadOnly(failures.ToArray());
        Errors = Array.AsReadOnly(errors.ToArray());
        IsComplete = isComplete;
    }

    public CheckOutcome Outcome { get; }

    public bool Passed => Outcome == CheckOutcome.Passed;

    public IReadOnlyList<RuleFailure> Failures { get; }

    public IReadOnlyList<EvaluationError> Errors { get; }

    public bool IsComplete { get; }
}

public sealed class SpecificationEvaluationException : Exception
{
    internal SpecificationEvaluationException(
        string ruleId,
        string ruleName,
        string nodePath,
        Exception innerException)
        : base($"Rule '{ruleId}' could not be evaluated at '{nodePath}'.", innerException)
    {
        RuleId = ruleId;
        RuleName = ruleName;
        NodePath = nodePath;
    }

    public string RuleId { get; }

    public string RuleName { get; }

    public string NodePath { get; }
}
