namespace XRay.Email.Archives;

/// <summary>The issues of an archive, each reported once, with an end so that a damaged file cannot fill the memory.</summary>
internal sealed class MailArchiveIssues
{
    private const int MaxIssues = 1000;

    private readonly Lock _lock = new();
    private readonly HashSet<MailArchiveIssue> _seen = [];
    private readonly List<MailArchiveIssue> _issues = [];

    public IReadOnlyList<MailArchiveIssue> Snapshot()
    {
        lock (_lock)
        {
            return _issues.ToArray();
        }
    }

    public void Add(string location, string message)
    {
        lock (_lock)
        {
            if (_issues.Count < MaxIssues && _seen.Add(new MailArchiveIssue(location, message)))
            {
                _issues.Add(new MailArchiveIssue(location, message));
                if (_issues.Count == MaxIssues)
                {
                    _issues.Add(new MailArchiveIssue(string.Empty, "Later issues are not listed."));
                }
            }
        }
    }
}
