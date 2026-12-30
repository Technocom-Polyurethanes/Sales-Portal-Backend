using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using sales_portal.core.Exceptions;

namespace sales_portal.api.Middleware;

/// <summary>
/// Translates application exceptions into RFC 7807 ProblemDetails responses.
/// The legacy <c>message</c> field is kept as an extension so existing clients that
/// read <c>response.message</c> keep working.
/// </summary>
public class ExceptionHandlingMiddleware
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly RequestDelegate _next;
    private readonly ILogger<ExceptionHandlingMiddleware> _logger;

    public ExceptionHandlingMiddleware(
        RequestDelegate next,
        ILogger<ExceptionHandlingMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (OfferValidationException exception)
        {
            // Offer validation carries a flat list of user-facing messages plus warnings
            // that the offer builder renders; keep message/errors/warnings and add the
            // ProblemDetails fields, with every error readable in `detail`.
            var detail = exception.Errors.Count > 0
                ? string.Join(" ", exception.Errors)
                : exception.Message;

            await WriteJsonAsync(context, StatusCodes.Status400BadRequest, new
            {
                type = "https://httpstatuses.io/400",
                title = "One or more validation errors occurred.",
                status = StatusCodes.Status400BadRequest,
                detail,
                message = exception.Message,
                errors = exception.Errors,
                warnings = exception.Warnings
            }, "application/problem+json");
        }
        catch (ValidationException exception)
        {
            await WriteProblemAsync(
                context,
                StatusCodes.Status400BadRequest,
                "One or more validation errors occurred.",
                exception.Message,
                exception.FieldErrors);
        }
        catch (NotFoundException exception)
        {
            await WriteProblemAsync(
                context,
                StatusCodes.Status404NotFound,
                "Not Found",
                exception.Message);
        }
        catch (ForbiddenException exception)
        {
            await WriteProblemAsync(
                context,
                StatusCodes.Status403Forbidden,
                "Forbidden",
                exception.Message,
                extensions: exception.Code is not null
                    ? new Dictionary<string, object?> { ["code"] = exception.Code }
                    : null);
        }
        catch (ConflictException exception)
        {
            Dictionary<string, object?>? extensions = null;
            if (exception.Code is not null || exception.Extensions is { Count: > 0 })
            {
                extensions = new Dictionary<string, object?>();
                if (exception.Extensions is not null)
                {
                    foreach (var (key, value) in exception.Extensions)
                    {
                        extensions[key] = value;
                    }
                }
                if (exception.Code is not null)
                {
                    extensions["code"] = exception.Code;
                }
            }

            await WriteProblemAsync(
                context,
                StatusCodes.Status409Conflict,
                "Conflict",
                exception.Message,
                extensions: extensions);
        }
        catch (QueueFullException exception)
        {
            context.Response.Headers["Retry-After"] = "30";
            await WriteProblemAsync(
                context,
                StatusCodes.Status429TooManyRequests,
                "Too Many Requests",
                exception.Message,
                extensions: new Dictionary<string, object?> { ["error_code"] = "queue_full" });
        }
        catch (UnauthorizedException exception)
        {
            await WriteProblemAsync(
                context,
                StatusCodes.Status401Unauthorized,
                "Unauthorized",
                exception.Message);
        }
        catch (UnauthorizedAccessException exception)
        {
            await WriteProblemAsync(
                context,
                StatusCodes.Status401Unauthorized,
                "Unauthorized",
                exception.Message);
        }
        catch (ChatException exception)
        {
            await WriteProblemAsync(
                context,
                exception.StatusCode,
                TitleFor(exception.StatusCode),
                exception.Message,
                extensions: new Dictionary<string, object?> { ["code"] = exception.Code });
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Unhandled exception while processing {Path}.", context.Request.Path);

            await WriteProblemAsync(
                context,
                StatusCodes.Status500InternalServerError,
                "An unexpected error occurred.",
                "An unexpected error occurred.");
        }
    }

    private static string TitleFor(int statusCode) => statusCode switch
    {
        400 => "Bad Request",
        403 => "Forbidden",
        404 => "Not Found",
        409 => "Conflict",
        410 => "Gone",
        413 => "Payload Too Large",
        415 => "Unsupported Media Type",
        429 => "Too Many Requests",
        507 => "Insufficient Storage",
        _ => "Request failed"
    };

    private static Task WriteProblemAsync(
        HttpContext context,
        int statusCode,
        string title,
        string? detail,
        IDictionary<string, string[]>? errors = null,
        IReadOnlyDictionary<string, object?>? extensions = null)
    {
        ProblemDetails problem = errors is { Count: > 0 }
            ? new ValidationProblemDetails(errors)
            : new ProblemDetails();

        problem.Status = statusCode;
        problem.Title = title;
        problem.Detail = detail;
        problem.Type = $"https://httpstatuses.io/{statusCode}";

        // Backwards-compatible alias for clients that read a top-level message.
        if (!string.IsNullOrWhiteSpace(detail))
        {
            problem.Extensions["message"] = detail;
        }

        if (extensions is not null)
        {
            foreach (var (key, value) in extensions)
            {
                problem.Extensions[key] = value;
            }
        }

        return WriteJsonAsync(context, statusCode, problem, "application/problem+json");
    }

    private static async Task WriteJsonAsync(
        HttpContext context,
        int statusCode,
        object payload,
        string contentType = "application/json")
    {
        if (context.Response.HasStarted)
        {
            return;
        }

        context.Response.Clear();
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = contentType;
        await context.Response.WriteAsync(JsonSerializer.Serialize(payload, payload.GetType(), JsonOptions));
    }
}
