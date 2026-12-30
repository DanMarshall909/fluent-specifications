namespace FluentSpecifications.EntityFrameworkCore;

/// <summary>Says which captured member could not be read.</summary>
internal sealed class CapturedReadException(string member, Exception cause) :
    InvalidOperationException($"'{member}' could not be read. See the inner exception.", cause)
{
    /// <summary>The member that a failed translation could not read, if that is why it failed.</summary>
    public static string? MemberBehind(Exception? exception)
    {
        for (; exception is not null; exception = exception.InnerException)
        {
            if (exception is CapturedReadException read)
            {
                return read.Member;
            }
        }

        return null;
    }

    private string Member { get; } = member;
}
