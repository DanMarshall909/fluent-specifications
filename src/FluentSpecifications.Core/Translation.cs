using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Serialization;

namespace FluentSpecifications;

public interface ISpecTranslator<T, TPlan>
{
    Preparation<TPlan> Prepare(Spec<T> specification);
}

/// <summary>
/// Says why infrastructure could not prepare a plan.
/// </summary>
/// <remarks>
/// Every member except <see cref="RuleId"/> is required in JSON. Missing, null, or blank members
/// are rejected with a <see cref="System.Text.Json.JsonException"/>.
/// </remarks>
public sealed record TranslationError
{
    public TranslationError(
        string code,
        string message,
        string nodePath,
        string? ruleId = null)
    {
        Code = code;
        Message = message;
        NodePath = nodePath;
        RuleId = ruleId;
    }

    /// <summary>
    /// For serializers. It turns malformed input into a
    /// <see cref="System.Text.Json.JsonException"/>. The exception is never in the JSON; the
    /// parameter only distinguishes this constructor from the other one.
    /// </summary>
    [JsonConstructor]
    [EditorBrowsable(EditorBrowsableState.Never)]
    public TranslationError(
        Exception? exception,
        string? code,
        string? message,
        string? nodePath,
        string? ruleId)
        : this(
            JsonMember.NotBlank(code, nameof(Code)),
            JsonMember.NotBlank(message, nameof(Message)),
            JsonMember.NotBlank(nodePath, nameof(NodePath)),
            ruleId)
    {
        Exception = exception;
    }

    // Required members need setters that a source-generated serializer context can see.
    [JsonRequired]
    public string Code
    {
        get;
        init => field = NotBlank(value);
    }

    [JsonRequired]
    public string Message
    {
        get;
        init => field = NotBlank(value);
    }

    [JsonRequired]
    public string NodePath
    {
        get;
        init => field = NotBlank(value);
    }

    public string? RuleId { get; }

    /// <summary>
    /// The provider exception behind this error, when there is one. It can name expressions
    /// and model details, so it is not serialized, printed, or compared.
    /// </summary>
    [JsonIgnore]
    public Exception? Exception { get; init; }

    /// <inheritdoc />
    public bool Equals(TranslationError? other) =>
        other is not null &&
        Code == other.Code &&
        Message == other.Message &&
        NodePath == other.NodePath &&
        RuleId == other.RuleId;

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Code, Message, NodePath, RuleId);

    private static string NotBlank(string value, [CallerMemberName] string member = "")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, member);
        return value;
    }

    private bool PrintMembers(StringBuilder builder)
    {
        builder.Append($"Code = {Code}, Message = {Message}, NodePath = {NodePath}, RuleId = {RuleId}");
        return true;
    }
}

public sealed class Preparation<TPlan>
{
    private readonly TPlan? _plan;

    private Preparation(
        bool isSuccess,
        TPlan? plan,
        IReadOnlyList<TranslationError> errors)
    {
        IsSuccess = isSuccess;
        _plan = plan;
        Errors = errors;
    }

    public bool IsSuccess { get; }

    public IReadOnlyList<TranslationError> Errors { get; }

    public static Preparation<TPlan> Succeeded(TPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return new Preparation<TPlan>(true, plan, Array.Empty<TranslationError>());
    }

    public static Preparation<TPlan> Failed(IEnumerable<TranslationError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        var snapshot = errors.ToArray();
        if (snapshot.Length == 0)
        {
            throw new ArgumentException(
                "A failed preparation requires at least one translation error.",
                nameof(errors));
        }

        if (snapshot.Any(static error => error is null))
        {
            throw new ArgumentException(
                "A translation error collection cannot contain null elements.",
                nameof(errors));
        }

        return new Preparation<TPlan>(
            false,
            default,
            Array.AsReadOnly(snapshot));
    }

    public TPlan GetPlanOrThrow()
    {
        if (!IsSuccess)
        {
            throw new SpecificationTranslationException(Errors);
        }

        return _plan!;
    }
}

public sealed class SpecificationTranslationException : Exception
{
    internal SpecificationTranslationException(IReadOnlyList<TranslationError> errors)
        : base(Describe(errors), Cause(errors))
    {
        Errors = errors;
    }

    public IReadOnlyList<TranslationError> Errors { get; }

    // Only the code and message: the provider exception can contain values and model details.
    private static string Describe(IReadOnlyList<TranslationError> errors)
    {
        var more = errors.Count > 1 ? $" (+{errors.Count - 1} more)" : "";
        return $"Specification translation failed: [{errors[0].Code}] {errors[0].Message}{more}";
    }

    private static Exception? Cause(IReadOnlyList<TranslationError> errors)
    {
        var causes = errors
            .Select(error => error.Exception)
            .OfType<Exception>()
            .ToArray();

        return causes.Length switch
        {
            0 => null,
            1 => causes[0],
            _ => new AggregateException(causes)
        };
    }
}
