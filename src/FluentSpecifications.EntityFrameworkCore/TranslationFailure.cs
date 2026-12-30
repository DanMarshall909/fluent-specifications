namespace FluentSpecifications.EntityFrameworkCore;

/// <summary>Recognizes the exceptions with which EF Core gives up on a query.</summary>
internal static class TranslationFailure
{
    // EF Core reports most failures as invalid operations. An argument exception comes from building
    // an expression that does not fit, for example when a rule passes a row to a delegate.
    public static bool Is(Exception exception) =>
        exception is InvalidOperationException or NotSupportedException or ArgumentException;

    /// <summary>Names the captured member that could not be read, if that is what went wrong.</summary>
    public static string Detail(Exception exception) =>
        CapturedReadException.MemberBehind(exception) is { } member ? $" Reading '{member}' failed." : "";
}
