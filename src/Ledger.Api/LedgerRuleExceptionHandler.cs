using Ledger.Api.Domain;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Ledger.Api;

/// <summary>
/// Turns a broken accounting rule into a 422 response, so controllers don't
/// each need a try/catch. Any other exception stays a plain 500 with no details.
/// </summary>
public class LedgerRuleExceptionHandler(IProblemDetailsService problems) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken ct)
    {
        if (exception is not LedgerRuleException broken) return false;

        context.Response.StatusCode = StatusCodes.Status422UnprocessableEntity;
        var details = new ProblemDetails
        {
            Status = StatusCodes.Status422UnprocessableEntity,
            Title = "This breaks a ledger rule.",
            Detail = broken.Message,
        };
        if (broken.Problems is not null) details.Extensions["problems"] = broken.Problems;
        return await problems.TryWriteAsync(new ProblemDetailsContext { HttpContext = context, ProblemDetails = details });
    }
}
