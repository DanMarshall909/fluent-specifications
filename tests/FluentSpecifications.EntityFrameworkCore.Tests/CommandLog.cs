using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace FluentSpecifications.EntityFrameworkCore.Tests;

/// <summary>Records every command a context starts, synchronous or not, of every kind.</summary>
internal sealed class CommandLog : DbCommandInterceptor
{
    private readonly List<string> _executed = [];

    public IReadOnlyList<string> Executed => _executed;

    public void Reset() => _executed.Clear();

    public override InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result) => Record(command, result);

    public override InterceptionResult<object> ScalarExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<object> result) => Record(command, result);

    public override InterceptionResult<int> NonQueryExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<int> result) => Record(command, result);

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default) => new(Record(command, result));

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<object> result,
        CancellationToken cancellationToken = default) => new(Record(command, result));

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default) => new(Record(command, result));

    private TResult Record<TResult>(DbCommand command, TResult result)
    {
        _executed.Add(command.CommandText);
        return result;
    }
}
