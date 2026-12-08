namespace Enhance.Api.Common;

public static class ApiResults
{
    public static IResult BadRequest(string message) =>
        Results.Problem(title: "Bad request", detail: message, statusCode: StatusCodes.Status400BadRequest);

    public static IResult NotFound(string message) =>
        Results.Problem(title: "Not found", detail: message, statusCode: StatusCodes.Status404NotFound);

    public static IResult Conflict(string message) =>
        Results.Problem(title: "Conflict", detail: message, statusCode: StatusCodes.Status409Conflict);

    public static IResult Unauthorized(string message = "Invalid credentials") =>
        Results.Problem(title: "Unauthorized", detail: message, statusCode: StatusCodes.Status401Unauthorized);

    public static IResult Forbidden(string message = "Not allowed") =>
        Results.Problem(title: "Forbidden", detail: message, statusCode: StatusCodes.Status403Forbidden);
}
