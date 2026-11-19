namespace A11y.Core.Models;

/// <summary>
/// An error whose message is safe to show to the person who asked for the scan: it names no path and no internal detail, and says what to do.
/// Every other exception of a scan is logged for the operator and the client gets a generic message.
/// </summary>
public sealed class UserFacingException : InvalidOperationException
{
    public UserFacingException(string message)
        : base(message)
    {
    }
}
