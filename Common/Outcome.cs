namespace Enhance.Api.Common;

/// <summary>
/// A move that either happened or was refused with a reason. The rules that guard the owner side are invariants of
/// the model rather than of one endpoint, so they are written where the model is and answered here; the endpoint that
/// calls them turns a <see cref="Refusal"/> into the response shape the rest of the API already uses.
/// </summary>
public readonly record struct Outcome<T>
{
    private Outcome(T? value, Domain.Validation.Refusal? refusal)
    {
        Value = value;
        Refusal = refusal;
    }

    public T? Value { get; }
    public Domain.Validation.Refusal? Refusal { get; }

    public bool Ok => Refusal is null;

    public static Outcome<T> Success(T value) => new(value, null);
    public static Outcome<T> Fail(Domain.Validation.Refusal refusal) => new(default, refusal);
    public static Outcome<T> Fail(string code, string message) => new(default, new Domain.Validation.Refusal(code, message));
}
