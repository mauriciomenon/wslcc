namespace WSLCC.Core.Models;

public sealed record ImageItem(
    string Repository,
    string Tag,
    string Id,
    string Size,
    string? CreatedAt,
    string? CreatedSince = null,
    string? Digest = null,
    int? Containers = null)
{
    private const string NoValue = "<none>";

    public string FullName => string.IsNullOrEmpty(Tag) || Tag == NoValue ? Repository : $"{Repository}:{Tag}";

    /// <summary>What a wslc command takes to name this image: an image without a repository has only its ID.</summary>
    public string Reference => string.IsNullOrEmpty(Repository) || Repository == NoValue ? Id : FullName;

    /// <summary>Without a name: left over by a pull or a build, and what "image prune" deletes. An empty tag only means that none was given.</summary>
    public bool IsDangling => string.IsNullOrEmpty(Repository) || Repository == NoValue || Tag == NoValue;

    /// <summary>Zero when wslc wrote something else.</summary>
    public long SizeBytes => ByteSize.Parse(Size);

    public string DisplayCreated => string.IsNullOrEmpty(CreatedSince) ? CreatedAt ?? "" : CreatedSince;

    public string DisplayDigest => string.IsNullOrEmpty(Digest) || Digest == NoValue ? "" : Digest;
}
