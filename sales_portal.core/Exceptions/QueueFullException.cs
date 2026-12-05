namespace sales_portal.core.Exceptions;

/// <summary>The caller already has the maximum number of unfinished jobs.</summary>
public class QueueFullException : Exception
{
    public QueueFullException(string message) : base(message) { }
}
