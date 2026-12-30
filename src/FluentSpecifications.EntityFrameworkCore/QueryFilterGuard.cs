using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;

namespace FluentSpecifications.EntityFrameworkCore;

/// <summary>
/// Refuses a rule or sort that ignores global query filters, or that cannot be checked for it.
/// </summary>
internal static class QueryFilterGuard
{
    // The subject names the rule or sort at the start of the message.
    public static TranslationError? Refuse(
        DbContext context,
        Expression expression,
        string subject,
        string nodePath,
        string? ruleId = null)
    {
        var inspector = new QuerySourceInspector(context);
        inspector.Inspect(expression);

        if (inspector.IgnoresQueryFilters)
        {
            return new TranslationError(
                EntityFrameworkTranslationErrorCodes.QueryFilterBypass,
                $"{subject} calls IgnoreQueryFilters, which would remove global query filters from the whole query.",
                nodePath,
                ruleId);
        }

        return inspector.UninspectableSource is { } source
            ? new TranslationError(
                EntityFrameworkTranslationErrorCodes.UninspectableQuerySource,
                $"{subject} gets a query or sequence from {source}, which cannot be checked for IgnoreQueryFilters without running it. Get the value before defining the rule and capture it.",
                nodePath,
                ruleId)
            : null;
    }
}
