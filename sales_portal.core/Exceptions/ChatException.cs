namespace sales_portal.core.Exceptions;

/// <summary>
/// A chat failure the client translates by <see cref="Code"/> (see the chat error code list).
/// </summary>
public class ChatException : Exception
{
    public ChatException(int statusCode, string code, string message) : base(message)
    {
        StatusCode = statusCode;
        Code = code;
    }

    public int StatusCode { get; }

    public string Code { get; }
}

/// <summary>The unique (sender, client_message_id) index lost a race: the original message exists.</summary>
public class DuplicateChatMessageException : Exception
{
}

/// <summary>A concurrent send claimed the same pending attachment first.</summary>
public class AttachmentAlreadyUsedException : Exception
{
}
