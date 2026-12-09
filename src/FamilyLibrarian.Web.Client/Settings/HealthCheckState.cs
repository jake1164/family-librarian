using System.Text.Json;

namespace FamilyLibrarian.Web.Client.Settings;

/// <summary>
/// One health check on a settings page, run when the page opens. A slower earlier run never replaces a newer one, and a
/// check that could not be run says so instead of leaving an old answer looking current.
/// </summary>
public sealed class HealthCheckState
{
    public const string CouldNotRunMessage = "This check could not be run. Reload the page to try again.";

    private int latest;

    public bool Checking { get; private set; }

    public bool CouldNotRun { get; private set; }

    public bool? Succeeded { get; private set; }

    public string? Message { get; private set; }

    public DateTimeOffset? CheckedAtUtc { get; private set; }

    /// <summary>For a check the host records: the saved answer, unless this page's check could not be run.</summary>
    public bool? Recorded(bool? saved) => CouldNotRun ? null : saved;

    /// <summary>Forgets the answer, when the settings it described have changed.</summary>
    public void Reset()
    {
        latest++;
        Checking = false;
        CouldNotRun = false;
        Succeeded = null;
        Message = null;
        CheckedAtUtc = null;
    }

    /// <param name="check">Runs the check. Null means the host gave no answer.</param>
    /// <param name="changed">Re-renders the page.</param>
    public async Task RunAsync(Func<Task<(bool Succeeded, string? Message)?>> check, Action changed)
    {
        ArgumentNullException.ThrowIfNull(check);
        ArgumentNullException.ThrowIfNull(changed);

        var run = ++latest;
        Checking = true;
        CouldNotRun = false;
        changed();

        (bool Succeeded, string? Message)? answer = null;
        try
        {
            answer = await check();
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or JsonException)
        {
            // Reported below as a check that could not be run.
        }

        if (run != latest)
        {
            return;
        }

        Checking = false;
        CouldNotRun = answer is null;
        Succeeded = answer?.Succeeded;
        Message = answer is { } given ? given.Message : CouldNotRunMessage;
        CheckedAtUtc = answer is null ? null : DateTimeOffset.UtcNow;
        changed();
    }
}
