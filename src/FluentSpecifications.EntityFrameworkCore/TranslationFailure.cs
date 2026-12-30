namespace FluentSpecifications.EntityFrameworkCore;

/// <summary>Recognizes the exceptions with which EF Core gives up on a query.</summary>
internal static class TranslationFailure
{
    // EF Core reports most failures as invalid operations. An argument exception comes from building
    // an expression that does not fit, for example when a rule passes a row to a delegate.
    public static bool Is(Exception exception) =>
        exception is InvalidOperationException or NotSupportedException or ArgumentException;
}
