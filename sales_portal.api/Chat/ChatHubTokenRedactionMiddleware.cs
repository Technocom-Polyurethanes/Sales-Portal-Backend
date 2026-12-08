namespace sales_portal.api.Chat;

/// <summary>
/// Keeps the hub's JWT out of anything that logs the request URL. The token arrives in the
/// query string (WebSockets cannot send headers); this middleware moves it into
/// <see cref="HttpContext.Items"/> and rewrites the query string without it, so later logging,
/// diagnostics and error pages never see it. Authentication reads the item first.
/// </summary>
public sealed class ChatHubTokenRedactionMiddleware
{
    public const string TokenItemKey = "chat_access_token";

    private readonly RequestDelegate _next;

    public ChatHubTokenRedactionMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        if (context.Request.Path.StartsWithSegments("/hubs/chat") &&
            context.Request.Query.TryGetValue("access_token", out var token) &&
            !string.IsNullOrEmpty(token))
        {
            context.Items[TokenItemKey] = token.ToString();

            var remaining = context.Request.Query
                .Where(pair => !string.Equals(pair.Key, "access_token", StringComparison.OrdinalIgnoreCase))
                .SelectMany(pair => pair.Value.Select(value =>
                    $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(value ?? string.Empty)}"))
                .ToArray();
            context.Request.QueryString = remaining.Length > 0
                ? new QueryString("?" + string.Join("&", remaining))
                : QueryString.Empty;
        }

        await _next(context);
    }
}
