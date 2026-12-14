namespace KrnlOffsetGenerator.Remote;

public sealed class FileDownloader
{
    private static readonly HttpClient SharedClient = CreateClient();

    public async Task<string> DownloadAsync(
        string url,
        string destinationPath,
        IDownloadProgress progress,
        CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }
        if (File.Exists(destinationPath) && new FileInfo(destinationPath).Length > 0)
        {
            progress.Report(100, $"Using cached file {Path.GetFileName(destinationPath)}");
            return destinationPath;
        }

        var partPath = destinationPath + ".part";
        using var response = await SharedClient.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength ?? -1;
        long readTotal = 0;
        await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
        {
            await using var target = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);
            var buffer = new byte[81920];
            var lastPercent = -1;
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                readTotal += read;
                if (total > 0)
                {
                    var percent = (int)(readTotal * 100 / total);
                    if (percent != lastPercent)
                    {
                        lastPercent = percent;
                        progress.Report(percent, $"Downloading {Path.GetFileName(destinationPath)} ({readTotal / 1048576} MB)");
                    }
                }
            }
            await target.FlushAsync(cancellationToken);
        }
        if (File.Exists(destinationPath))
        {
            File.Delete(destinationPath);
        }
        File.Move(partPath, destinationPath);
        progress.Report(100, $"Downloaded {Path.GetFileName(destinationPath)} ({readTotal / 1048576} MB)");
        return destinationPath;
    }

    public static string ComputeSha256(string path)
    {
        using var stream = File.OpenRead(path);
        using var sha = System.Security.Cryptography.SHA256.Create();
        var hash = sha.ComputeHash(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("KrnlOffsetGenerator/1.0");
        return client;
    }
}
