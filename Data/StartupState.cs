namespace Enhance.Api.Data;

/// <summary>
/// What the first-run work managed to do. The steps that run before the API listens (migrations, additive schema
/// patches, reference data) used to be able to end the process, and a process that dies before it listens answers
/// every request with IIS HTTP 500.30 and says nothing about why. They are caught now and recorded here instead, so
/// /api/health can name the problem from outside the host.
/// </summary>
public sealed class StartupState
{
    private readonly List<string> _problems = new();

    public IReadOnlyList<string> Problems
    {
        get { lock (_problems) return _problems.ToArray(); }
    }

    public void Fail(string step, Exception exception)
    {
        lock (_problems) _problems.Add($"{step}: {exception.GetType().Name}: {exception.Message}");
    }
}
