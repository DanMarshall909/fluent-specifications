using System.ComponentModel;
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

/// <summary>
/// Explains why a rule failed, or which rule matched beneath a failed negation.
/// </summary>
/// <remarks>
/// Every member except <see cref="Code"/> and <see cref="Path"/> is required in JSON. Missing
/// or null members are rejected with a <see cref="System.Text.Json.JsonException"/>.
/// </remarks>
public sealed record RuleFailure(
    [property: JsonRequired] RuleFailureKind Kind,
    [property: JsonRequired] string RuleId,
    [property: JsonRequired] string Name,
    [property: JsonRequired] string Message,
    string? Code,
    string? Path,
    [property: JsonRequired] string NodePath,
    [property: JsonRequired] IReadOnlyDictionary<string, object?> Context,
    [property: JsonRequired] IReadOnlyList<RuleFailure> Causes) : IJsonOnDeserialized
{
    void IJsonOnDeserialized.OnDeserialized()
    {
        JsonMember.NotNull(RuleId, nameof(RuleId));
        JsonMember.NotNull(Name, nameof(Name));
        JsonMember.NotNull(Message, nameof(Message));
        JsonMember.NotNull(NodePath, nameof(NodePath));
        JsonMember.NotNull(Context, nameof(Context));
        JsonMember.NoNulls(Causes, nameof(Causes));
    }
}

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
/// <remarks>
/// Errors are equal when these members are equal. All of them are required in JSON, and
/// missing or null members are rejected with a <see cref="System.Text.Json.JsonException"/>.
/// </remarks>
[method: JsonConstructor]
public sealed record EvaluationError(
    [property: JsonRequired] string RuleId,
    [property: JsonRequired] string Name,
    [property: JsonRequired] string NodePath,
    [property: JsonRequired] string ExceptionType,
    [property: JsonRequired] string ExceptionMessage) : IJsonOnDeserialized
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
    /// It is never serialized, printed, or compared.
    /// </summary>
    [JsonIgnore]
    public Exception? Exception { get; init; }

    /// <inheritdoc />
    public bool Equals(EvaluationError? other) =>
        other is not null &&
        RuleId == other.RuleId &&
        Name == other.Name &&
        NodePath == other.NodePath &&
        ExceptionType == other.ExceptionType &&
        ExceptionMessage == other.ExceptionMessage;

    /// <inheritdoc />
    public override int GetHashCode() =>
        HashCode.Combine(RuleId, Name, NodePath, ExceptionType, ExceptionMessage);

    void IJsonOnDeserialized.OnDeserialized()
    {
        JsonMember.NotNull(RuleId, nameof(RuleId));
        JsonMember.NotNull(Name, nameof(Name));
        JsonMember.NotNull(NodePath, nameof(NodePath));
        JsonMember.NotNull(ExceptionType, nameof(ExceptionType));
        JsonMember.NotNull(ExceptionMessage, nameof(ExceptionMessage));
    }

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
/// <remarks>
/// Every member except <see cref="Passed"/> is required in JSON. Missing or null members are
/// rejected with a <see cref="System.Text.Json.JsonException"/>.
/// </remarks>
public sealed class CheckResult
{
    /// <summary>
    /// Creates a result. Applications normally get one from <see cref="Spec{T}.Check"/>;
    /// this constructor exists for test doubles.
    /// </summary>
    public CheckResult(
        CheckOutcome outcome,
        IReadOnlyList<RuleFailure> failures,
        IReadOnlyList<EvaluationError> errors,
        bool isComplete)
    {
        Outcome = outcome;
        Failures = failures;
        Errors = errors;
        IsComplete = isComplete;
    }

    /// <summary>
    /// For serializers. It turns malformed input into a
    /// <see cref="System.Text.Json.JsonException"/>.
    /// </summary>
    [JsonConstructor]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public CheckResult(
        bool isComplete,
        CheckOutcome outcome,
        IReadOnlyList<RuleFailure>? failures,
        IReadOnlyList<EvaluationError>? errors)
        : this(
            outcome,
            JsonMember.NoNulls(failures, nameof(Failures)),
            JsonMember.NoNulls(errors, nameof(Errors)),
            isComplete)
    {
    }

    // Required members need setters that a source-generated serializer context can see.
    [JsonRequired]
    public CheckOutcome Outcome { get; init; }

    public bool Passed => Outcome == CheckOutcome.Passed;

    [JsonRequired]
    public IReadOnlyList<RuleFailure> Failures
    {
        get;
        init => field = Snapshot(value);
    }

    [JsonRequired]
    public IReadOnlyList<EvaluationError> Errors
    {
        get;
        init => field = Snapshot(value);
    }

    [JsonRequired]
    public bool IsComplete { get; init; }

    private static IReadOnlyList<TItem> Snapshot<TItem>(IReadOnlyList<TItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return Array.AsReadOnly(items.ToArray());
    }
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
