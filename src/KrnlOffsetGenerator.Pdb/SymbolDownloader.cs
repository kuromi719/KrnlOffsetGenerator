using KrnlOffsetGenerator.Remote;

namespace KrnlOffsetGenerator.Pdb;

public sealed class SymbolDownloader
{
    private static readonly HttpClient SharedClient = CreateClient();

    public async Task<string> GetPdbAsync(PeInfo peInfo, IDownloadProgress progress, CancellationToken cancellationToken)
    {
        var destination = CachePaths.SymbolFile(peInfo.PdbName, peInfo.PdbGuidAge);
        if (File.Exists(destination) && new FileInfo(destination).Length > 0)
        {
            progress.Report(100, $"Using cached symbol file {peInfo.PdbName}");
            return destination;
        }
        var directory = Path.GetDirectoryName(destination);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        var url = $"https://msdl.microsoft.com/download/symbols/{peInfo.PdbName}/{peInfo.PdbGuidAge}/{peInfo.PdbName}";
        progress.Report(0, $"Downloading {peInfo.PdbName} from Microsoft Symbol Server");
        using var response = await SharedClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        var partPath = destination + ".part";
        await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
        {
            await using var target = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
            await source.CopyToAsync(target, cancellationToken);
            await target.FlushAsync(cancellationToken);
        }
        if (File.Exists(destination))
        {
            File.Delete(destination);
        }
        File.Move(partPath, destination);
        progress.Report(100, $"Downloaded {peInfo.PdbName}");
        return destination;
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("KrnlOffsetGenerator/1.0");
        return client;
    }
}
