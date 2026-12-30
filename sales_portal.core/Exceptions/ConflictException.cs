namespace sales_portal.core.Exceptions;

public class ConflictException : Exception
{
    public string? Code { get; }

    public IReadOnlyDictionary<string, object?>? Extensions { get; }

    public ConflictException(
        string message,
        string? code = null,
        IReadOnlyDictionary<string, object?>? extensions = null)
        : base(message)
    {
        Code = code;
        Extensions = extensions;
    }
}
