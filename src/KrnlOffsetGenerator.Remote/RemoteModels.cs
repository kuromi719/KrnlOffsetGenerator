using KrnlOffsetGenerator.Core;

namespace KrnlOffsetGenerator.Remote;

public sealed record KernelBinaryInfo(
    BuildFamily Family,
    string Kb,
    string FileVersion,
    uint Revision,
    string Sha256,
    string DownloadUrl,
    string Title);

public interface IKernelSource
{
    Task<KernelBinaryInfo> FindLatestAsync(BuildFamily family, CancellationToken cancellationToken);
}

public interface IDownloadProgress
{
    void Report(int percent, string message);
}

public sealed class NullDownloadProgress : IDownloadProgress
{
    public static NullDownloadProgress Instance { get; } = new();
    public void Report(int percent, string message)
    {
    }
}
