namespace sales_portal.core.Exceptions;

/// <summary>Thrown when an authenticated user lacks permission for a specific action or workflow state.</summary>
public class ForbiddenException : Exception
{
    public string? Code { get; }

    public ForbiddenException(string message, string? code = null) : base(message)
    {
        Code = code;
    }
}
