namespace Enhance.Api.Common;

public static class ApiResults
{
    /// <summary>
    /// A refusal that carries a code as well as its sentence. The sentence stays for logs and for clients that do not
    /// translate; the code is the stable half a screen composes its own words from, in whatever language it is in.
    /// </summary>
    public static IResult Coded(int statusCode, string title, string message, string code,
        IReadOnlyDictionary<string, object?>? parameters = null) =>
        Results.Problem(title: title, detail: message, statusCode: statusCode,
            extensions: new Dictionary<string, object?>
            {
                ["errorCode"] = code,
                ["errorParams"] = parameters ?? new Dictionary<string, object?>()
            });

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

    /// <summary>A forbidden answer a screen can say in its own language, with the numbers the sentence would carry.</summary>
    public static IResult Forbidden(string message, string code, IReadOnlyDictionary<string, object?>? parameters = null) =>
        Coded(StatusCodes.Status403Forbidden, "Forbidden", message, code, parameters);
}
