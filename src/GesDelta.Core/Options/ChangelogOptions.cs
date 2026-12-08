namespace GesDelta.Core.Options;

public sealed class ChangelogOptions
{
    public int GroupsPerPage { get; set; } = 20;
    public bool IsValid() => GroupsPerPage is > 0 and < int.MaxValue;
}
