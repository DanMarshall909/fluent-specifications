using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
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
/// Every member except <see cref="Code"/> and <see cref="Path"/> is required. A null member, a
/// null cause, or an undefined <see cref="Kind"/> is rejected with an
/// <see cref="ArgumentException"/>, or with a <see cref="System.Text.Json.JsonException"/> when
/// it comes from JSON.
/// </remarks>
public sealed record RuleFailure(
    RuleFailureKind Kind,
    string RuleId,
    string Name,
    string Message,
    string? Code,
    string? Path,
    string NodePath,
    IReadOnlyDictionary<string, object?> Context,
    IReadOnlyList<RuleFailure> Causes)
{
    /// <summary>
    /// For serializers. It turns malformed input into a
    /// <see cref="System.Text.Json.JsonException"/>.
    /// </summary>
    [JsonConstructor]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public RuleFailure(
        string? ruleId,
        RuleFailureKind kind,
        string? name,
        string? message,
        string? code,
        string? path,
        string? nodePath,
        IReadOnlyDictionary<string, object?>? context,
        IReadOnlyList<RuleFailure>? causes)
        : this(
            JsonMember.Defined(kind, nameof(Kind)),
            JsonMember.NotNull(ruleId, nameof(RuleId)),
            JsonMember.NotNull(name, nameof(Name)),
            JsonMember.NotNull(message, nameof(Message)),
            code,
            path,
            JsonMember.NotNull(nodePath, nameof(NodePath)),
            JsonMember.NotNull(context, nameof(Context)),
            JsonMember.NoNulls(causes, nameof(Causes)))
    {
    }

    [JsonRequired]
    public RuleFailureKind Kind { get; init => field = Member.Defined(value); } = Member.Defined(Kind);

    [JsonRequired]
    public string RuleId { get; init => field = Member.NotNull(value); } = Member.NotNull(RuleId);

    [JsonRequired]
    public string Name { get; init => field = Member.NotNull(value); } = Member.NotNull(Name);

    [JsonRequired]
    public string Message { get; init => field = Member.NotNull(value); } = Member.NotNull(Message);

    [JsonRequired]
    public string NodePath { get; init => field = Member.NotNull(value); } = Member.NotNull(NodePath);

    [JsonRequired]
    public IReadOnlyDictionary<string, object?> Context
    {
        get;
        init => field = Member.NotNull(value);
    } = Member.NotNull(Context);

    [JsonRequired]
    public IReadOnlyList<RuleFailure> Causes
    {
        get;
        init => field = Member.NoNulls(value);
    } = Member.NoNulls(Causes);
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
/// Errors are equal when these members are equal. All of them are required: a null is rejected
/// with an <see cref="ArgumentException"/>, or with a
/// <see cref="System.Text.Json.JsonException"/> when it comes from JSON.
/// </remarks>
public sealed record EvaluationError(
    string RuleId,
    string Name,
    string NodePath,
    string ExceptionType,
    string ExceptionMessage)
{
    /// <summary>
    /// For serializers. It turns malformed input into a
    /// <see cref="System.Text.Json.JsonException"/>. The exception is never in the JSON; the
    /// parameter only distinguishes this constructor from the others.
    /// </summary>
    [JsonConstructor]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public EvaluationError(
        Exception? exception,
        string? ruleId,
        string? name,
        string? nodePath,
        string? exceptionType,
        string? exceptionMessage)
        : this(
            JsonMember.NotNull(ruleId, nameof(RuleId)),
            JsonMember.NotNull(name, nameof(Name)),
            JsonMember.NotNull(nodePath, nameof(NodePath)),
            JsonMember.NotNull(exceptionType, nameof(ExceptionType)),
            JsonMember.NotNull(exceptionMessage, nameof(ExceptionMessage)))
    {
        Exception = exception;
    }

    /// <summary>
    /// Creates an error for an exception caught in this process.
    /// </summary>
    public EvaluationError(string ruleId, string name, string nodePath, Exception exception)
        : this(
            ruleId,
            name,
            nodePath,
            TypeName(exception),
            exception.Message ?? string.Empty)
    {
        Exception = exception;
    }

    [JsonRequired]
    public string RuleId { get; init => field = Member.NotNull(value); } = Member.NotNull(RuleId);

    [JsonRequired]
    public string Name { get; init => field = Member.NotNull(value); } = Member.NotNull(Name);

    [JsonRequired]
    public string NodePath { get; init => field = Member.NotNull(value); } = Member.NotNull(NodePath);

    [JsonRequired]
    public string ExceptionType
    {
        get;
        init => field = Member.NotNull(value);
    } = Member.NotNull(ExceptionType);

    [JsonRequired]
    public string ExceptionMessage
    {
        get;
        init => field = Member.NotNull(value);
    } = Member.NotNull(ExceptionMessage);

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
/// The outcome always agrees with the contents: a passed result has no failures, a failed result
/// has at least one, and an error result has at least one error and no failures. Evaluation errors
/// can accompany any outcome. Anything else, and any null, is rejected with an
/// <see cref="ArgumentException"/>, or with a <see cref="System.Text.Json.JsonException"/> when it
/// comes from JSON. Every member except <see cref="Passed"/> is required in JSON.
/// </remarks>
public sealed class CheckResult
{
    private readonly CheckOutcome _outcome;
    private readonly IReadOnlyList<RuleFailure> _failures;
    private readonly IReadOnlyList<EvaluationError> _errors;

    /// <summary>
    /// Creates a result. Applications normally get one from <see cref="Spec{T}.Check"/>;
    /// this constructor exists for test doubles.
    /// </summary>
    /// <exception cref="ArgumentException">The outcome contradicts the contents.</exception>
    public CheckResult(
        CheckOutcome outcome,
        IReadOnlyList<RuleFailure> failures,
        IReadOnlyList<EvaluationError> errors,
        bool isComplete)
    {
        _outcome = outcome;
        _failures = Snapshot(failures);
        _errors = Snapshot(errors);
        IsComplete = isComplete;
        RequireConsistency();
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
            Consistent(
                outcome,
                JsonMember.NoNulls(failures, nameof(Failures)),
                JsonMember.NoNulls(errors, nameof(Errors))),
            failures!,
            errors!,
            isComplete)
    {
    }

    // Required members need setters that a source-generated serializer context can see.
    [JsonRequired]
    public CheckOutcome Outcome
    {
        get => _outcome;
        init
        {
            _outcome = value;
            RequireConsistency();
        }
    }

    public bool Passed => Outcome == CheckOutcome.Passed;

    [JsonRequired]
    public IReadOnlyList<RuleFailure> Failures
    {
        get => _failures;
        init
        {
            _failures = Snapshot(value);
            RequireConsistency();
        }
    }

    [JsonRequired]
    public IReadOnlyList<EvaluationError> Errors
    {
        get => _errors;
        init
        {
            _errors = Snapshot(value);
            RequireConsistency();
        }
    }

    [JsonRequired]
    public bool IsComplete { get; init; }

    private void RequireConsistency()
    {
        if (Inconsistency(_outcome, _failures.Count, _errors.Count) is { } problem)
        {
            throw new ArgumentException(problem);
        }
    }

    private static CheckOutcome Consistent(
        CheckOutcome outcome,
        IReadOnlyList<RuleFailure> failures,
        IReadOnlyList<EvaluationError> errors) =>
        Inconsistency(outcome, failures.Count, errors.Count) is { } problem
            ? throw new JsonException(problem)
            : outcome;

    private static string? Inconsistency(CheckOutcome outcome, int failures, int errors) => outcome switch
    {
        CheckOutcome.Passed when failures > 0 => "A passed result cannot have failures.",
        CheckOutcome.Failed when failures == 0 => "A failed result needs at least one failure.",
        CheckOutcome.Error when errors == 0 => "An error result needs at least one evaluation error.",
        CheckOutcome.Error when failures > 0 => "An error result cannot have failures.",
        CheckOutcome.Passed or CheckOutcome.Failed or CheckOutcome.Error => null,
        _ => $"The value of '{nameof(Outcome)}' is not a defined outcome."
    };

    private static IReadOnlyList<TItem> Snapshot<TItem>(
        IReadOnlyList<TItem> items,
        [CallerArgumentExpression(nameof(items))] string member = "")
        where TItem : class
    {
        ArgumentNullException.ThrowIfNull(items, member);
        return Array.AsReadOnly(Member.NoNulls(items.ToArray(), member));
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
