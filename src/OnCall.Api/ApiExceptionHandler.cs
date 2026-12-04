using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using OnCall.Data;

namespace OnCall.Api;

/// <summary>
/// Maps exceptions from the stores and domain to problem details: not found → 404, invalid input or an action
/// not allowed in the current state → 400, database constraint (duplicate, still referenced, published) → 409.
/// </summary>
public sealed class ApiExceptionHandler(IProblemDetailsService problemDetails, ILogger<ApiExceptionHandler> log) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext http, Exception exception, CancellationToken cancellationToken)
    {
        var (status, title) = exception switch
        {
            KeyNotFoundException => (StatusCodes.Status404NotFound, "Not found"),
            DuplicateValueException => (StatusCodes.Status409Conflict, "Already in use"),
            ArgumentException or InvalidOperationException or FormatException or InvalidDataException
                or BadHttpRequestException => (StatusCodes.Status400BadRequest, "Request not valid"),
            SqliteException { SqliteErrorCode: 19 } => (StatusCodes.Status409Conflict, "Conflicts with existing data"), // SQLITE_CONSTRAINT
            _ => (0, ""),
        };
        if (status == 0) return false; // unexpected: let the default handler log it and return 500

        log.LogInformation("{Status} {Path}: {Message}", status, http.Request.Path, exception.Message);
        http.Response.StatusCode = status;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = http,
            Exception = exception,
            ProblemDetails = new ProblemDetails { Status = status, Title = title, Detail = exception.Message },
        });
    }
}
