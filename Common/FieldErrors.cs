using System.Text.RegularExpressions;
using Enhance.Api.Domain.Validation;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Enhance.Api.Common;

/// <summary>
/// A refusal a screen can write for itself: a stable code, and the values it needs to say it in any language. The
/// English sentence in <c>errors</c> stays exactly as it was, for logs and for anything that only speaks English; this
/// is the same refusal in a form a translated screen can compose.
/// </summary>
public sealed record FieldErrorCode(string Code, IReadOnlyDictionary<string, object?> Params);

/// <summary>
/// Collects field-level errors and returns the standard 400 shape: { errors: { field: [messages] } }.
/// Every endpoint validates through this, whether or not the request came from our own form.
/// </summary>
public sealed class FieldErrors
{
    private readonly Dictionary<string, List<string>> _errors = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FieldErrorCode> _codes = new(StringComparer.OrdinalIgnoreCase);

    private FieldErrors Add(string field, string message)
    {
        if (!_errors.TryGetValue(field, out var list)) _errors[field] = list = [];
        list.Add(message);
        return this;
    }

    public bool Any => _errors.Count > 0;

    public FieldErrors Required(string field, string? value)
        => string.IsNullOrWhiteSpace(value) ? Add(field, $"{field} is required.") : this;

    public FieldErrors Email(string field, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return Add(field, $"{field} is required.");
        if (value.Length > RuleSet.EmailMax) return Add(field, $"{field} is too long.");
        return Regex.IsMatch(value.Trim(), RuleSet.EmailPattern) ? this : Add(field, $"{field} is not a valid email address.");
    }

    public FieldErrors Phone(string field, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return this; // optional unless Required is also called
        return Regex.IsMatch(value.Trim(), RuleSet.PhonePattern) ? this : Add(field, $"{field} is not a valid phone number.");
    }

    public FieldErrors Length(string field, string? value, int min, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return Add(field, $"{field} is required.");
        var length = value.Trim().Length;
        if (length < min) return Add(field, $"{field} must be at least {min} characters.");
        return length > max ? Add(field, $"{field} must be at most {max} characters.") : this;
    }

    public FieldErrors Range(string field, decimal? value, decimal min, decimal max)
    {
        if (value is null) return Add(field, $"{field} is required.");
        return value < min || value > max ? Add(field, $"{field} must be between {min} and {max}.") : this;
    }

    public FieldErrors Matches(string field, string? value, string pattern, string message)
        => string.IsNullOrWhiteSpace(value) || Regex.IsMatch(value.Trim(), pattern) ? this : Add(field, message);

    public FieldErrors In(string field, string? value, IReadOnlyCollection<string> allowed)
    {
        if (string.IsNullOrWhiteSpace(value)) return Add(field, $"{field} is required.");
        return allowed.Contains(value, StringComparer.OrdinalIgnoreCase)
            ? this
            : Add(field, $"{field} must be one of: {string.Join(", ", allowed)}.");
    }

    public FieldErrors Custom(string field, bool failed, string message) => failed ? Add(field, message) : this;

    /// <summary>
    /// The machine readable half of a refusal, for the fields that have one: the code names the rule, and the
    /// parameters carry the values behind it. It never replaces the sentence, and a field with no code keeps the
    /// response exactly as it was.
    /// </summary>
    public FieldErrors Code(string field, string code, IReadOnlyDictionary<string, object?>? parameters = null)
    {
        _codes[field] = new FieldErrorCode(code, parameters ?? new Dictionary<string, object?>());
        return this;
    }

    public IResult Problem()
    {
        var result = TypedResults.ValidationProblem(
            _errors.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray()),
            title: "One or more fields are invalid.");
        // Beside errors, keyed the same way, so a screen reads errorCodes[field] and never has to parse the sentence.
        if (_codes.Count > 0) result.ProblemDetails.Extensions["errorCodes"] = _codes;
        return result;
    }
}
