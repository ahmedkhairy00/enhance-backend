namespace Enhance.Api.Data;

/// <summary>
/// What the first-run work managed to do. The steps that run before the API listens (migrations, additive schema
/// patches, reference data) used to be able to end the process, and a process that dies before it listens answers
/// every request with IIS HTTP 500.30 and says nothing about why. They are caught now and recorded here instead, so
/// /api/health can name the problem from outside the host.
///
/// The content seed runs after the API is listening (Data/SeedRunner.cs), which means a site can answer requests for
/// a while before its catalogue exists. <see cref="Seed"/> is that window made visible: a host, or a test, can ask
/// whether the content is in instead of guessing from the figures it moves while it is being written.
/// </summary>
public sealed class StartupState
{
    private readonly List<string> _problems = new();
    private volatile string _seed = "pending";

    public IReadOnlyList<string> Problems
    {
        get { lock (_problems) return _problems.ToArray(); }
    }

    /// <summary>pending, running, finished, failed or stopped (the process went down mid-seed).</summary>
    public string Seed => _seed;

    public void SeedRunning() => _seed = "running";

    public void SeedFinished() => _seed = "finished";

    public void SeedFailed() => _seed = "failed";

    public void SeedStopped() => _seed = "stopped";

    public void Fail(string step, Exception exception)
    {
        lock (_problems) _problems.Add($"{step}: {exception.GetType().Name}: {exception.Message}");
    }
}
