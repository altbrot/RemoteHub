using Microsoft.AspNetCore.Diagnostics;
using RemoteHub.Core.Devices;
using RemoteHub.Core.Remotes;
using RemoteHub.Core.Scenes;
using RemoteHub.Server.Updates;

namespace RemoteHub.Server.Api;

/// <summary>Übersetzt Fehler aus Kern und Treibern in Problem-Details-Antworten (RFC 9457).</summary>
public sealed class ApiExceptionHandler(IProblemDetailsService problemDetails, ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        if (exception is ValidationException validation)
        {
            var result = TypedResults.ValidationProblem(validation.Errors, title: "Ungültige Eingaben");
            await result.ExecuteAsync(context);
            return true;
        }

        (int Status, string Title)? mapped = exception switch
        {
            DeviceNotFoundException or SceneNotFoundException or RemoteNotFoundException => (StatusCodes.Status404NotFound, "Nicht gefunden"),
            RemoteKeyNotAssignedException => (StatusCodes.Status404NotFound, "Taste nicht belegt"),
            NotSupportedException => (StatusCodes.Status400BadRequest, "Nicht unterstützt"),
            UpdateException update => (update.StatusCode, "Update nicht möglich"),
            DeviceUnavailableException => (StatusCodes.Status503ServiceUnavailable, "Gerät nicht verfügbar"),
            BadHttpRequestException bad => (bad.StatusCode, "Ungültige Anfrage"),
            _ => null,
        };
        if (mapped is null)
        {
            return false;
        }

        if (exception is DeviceUnavailableException)
        {
            logger.LogWarning("{Message}", exception.Message);
        }

        context.Response.StatusCode = mapped.Value.Status;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            Exception = exception,
            ProblemDetails = { Status = mapped.Value.Status, Title = mapped.Value.Title, Detail = exception.Message },
        });
    }
}
