namespace ClearUninstall.Models;

public sealed record FolderSliceData(
    string Name,
    string FullPath,
    bool IsDirectory,
    bool IsReparse,
    long SizeBytes,
    int FileCount,
    double Percent);

public sealed record LargeFileData(
    string Name,
    string FullPath,
    string RelativeDirectory,
    long SizeBytes,
    double Percent);

public sealed record NamedSize(string Name, long SizeBytes, int Count, double Percent);

public sealed class FolderReport
{
    public required string RootPath { get; init; }
    public long TotalBytes { get; init; }
    public int FileCount { get; init; }
    public int FolderCount { get; init; }
    public int UnreadableCount { get; init; }
    public bool TruncatedChildren { get; init; }
    public TimeSpan Elapsed { get; init; }
    public string Insight { get; init; } = string.Empty;
    public IReadOnlyList<FolderSliceData> Children { get; init; } = [];
    public IReadOnlyList<NamedSize> Categories { get; init; } = [];
    public IReadOnlyList<NamedSize> Extensions { get; init; } = [];
    public IReadOnlyList<LargeFileData> LargestFiles { get; init; } = [];
}
