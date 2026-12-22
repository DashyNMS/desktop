namespace DesktopNMS.ViewModels;

/// <summary>Where an integration's connection test has got to.</summary>
public enum IntegrationTestState
{
    NotRun,
    Running,
    Passed,
    Failed,
}

/// <summary>
/// What a Test connection button found, shown as a tag beside it (#693). One
/// value rather than separate text and outcome, so the tag can never pair one
/// test's colour with another's words.
/// </summary>
/// <param name="Tag">The tag's few words, e.g. "Connected · 3 streams".</param>
/// <param name="Detail">What went wrong and what to do, too long for a tag.</param>
public sealed record IntegrationTestResult(IntegrationTestState State, string Tag = "", string Detail = "")
{
    public static readonly IntegrationTestResult None = new(IntegrationTestState.NotRun);

    public static readonly IntegrationTestResult Running = new(IntegrationTestState.Running, "Testing…");

    public static IntegrationTestResult Passed(string tag) => new(IntegrationTestState.Passed, tag);

    public static IntegrationTestResult Failed(string? detail) => new(IntegrationTestState.Failed, "Not connected", detail ?? string.Empty);

    public bool HasResult => State != IntegrationTestState.NotRun;

    public bool IsPassed => State == IntegrationTestState.Passed;

    public bool IsFailed => State == IntegrationTestState.Failed;

    public bool HasDetail => Detail.Length > 0;

    /// <summary>The tag and its detail as one sentence, for screen readers.</summary>
    public string Announcement => HasDetail ? $"{Tag}. {Detail}" : Tag;
}
