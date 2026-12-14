using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using KrnlOffsetGenerator.Core;

namespace KrnlOffsetGenerator.Remote;

public sealed class WinbindexSource : IKernelSource
{
    private const string IndexUrl = "https://winbindex.m417z.com/data/by_filename_compressed/ntoskrnl.exe.json.gz";
    private const string SymbolBase = "https://msdl.microsoft.com/download/symbols";
    private static readonly HttpClient SharedClient = CreateClient();
    private JsonDocument? _index;

    public async Task<KernelBinaryInfo> FindLatestAsync(BuildFamily family, CancellationToken cancellationToken)
    {
        _index ??= await LoadIndexAsync(cancellationToken);
        KernelBinaryInfo? best = null;
        var bestRevision = 0u;
        var bestDate = string.Empty;
        foreach (var entry in _index.RootElement.EnumerateObject())
        {
            var candidate = TryCandidate(entry.Value, family);
            if (candidate is null)
            {
                continue;
            }
            var candidateValue = candidate.Value;
            if (best is null || candidateValue.Info.Revision > bestRevision || (candidateValue.Info.Revision == bestRevision && string.Compare(candidateValue.ReleaseDate, bestDate, StringComparison.Ordinal) > 0))
            {
                best = candidateValue.Info;
                bestRevision = candidateValue.Info.Revision;
                bestDate = candidateValue.ReleaseDate;
            }
        }
        return best ?? throw new InvalidOperationException($"No downloadable x64 kernel binary indexed for Windows 11 {family.VersionLabel} in Winbindex");
    }

    private static async Task<JsonDocument> LoadIndexAsync(CancellationToken cancellationToken)
    {
        using var response = await SharedClient.GetAsync(IndexUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        await using var compressed = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var gzip = new GZipStream(compressed, CompressionMode.Decompress);
        return await JsonDocument.ParseAsync(gzip, default, cancellationToken);
    }

    private static (KernelBinaryInfo Info, string ReleaseDate)? TryCandidate(JsonElement entry, BuildFamily family)
    {
        if (!entry.TryGetProperty("fileInfo", out var fileInfo))
        {
            return null;
        }
        if (!fileInfo.TryGetProperty("machineType", out var machine) || machine.GetInt32() != 0x8664)
        {
            return null;
        }
        if (!fileInfo.TryGetProperty("timestamp", out var timestamp) || !fileInfo.TryGetProperty("virtualSize", out var virtualSize))
        {
            return null;
        }
        var timestampValue = timestamp.GetUInt32();
        var virtualSizeValue = virtualSize.GetUInt32();
        if (timestampValue == 0 || virtualSizeValue == 0)
        {
            return null;
        }
        var version = fileInfo.TryGetProperty("version", out var versionProperty) ? versionProperty.GetString() ?? string.Empty : string.Empty;
        var revision = ParseRevision(version);
        var sha256 = fileInfo.TryGetProperty("sha256", out var shaProperty) ? shaProperty.GetString() ?? string.Empty : string.Empty;
        if (!entry.TryGetProperty("windowsVersions", out var windowsVersions))
        {
            return null;
        }
        var match = FindUpdate(windowsVersions, family.WinbindexKey);
        if (match is null)
        {
            return null;
        }
        var heading = match.Value.Heading;
        if (heading.Contains("Preview", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        var index = timestampValue.ToString("X8", CultureInfo.InvariantCulture) + virtualSizeValue.ToString("x", CultureInfo.InvariantCulture);
        var url = $"{SymbolBase}/ntoskrnl.exe/{index}/ntoskrnl.exe";
        var info = new KernelBinaryInfo(family, match.Value.Kb, version, revision, sha256, url, heading);
        return (info, match.Value.ReleaseDate);
    }

    private static (string Kb, string Heading, string ReleaseDate)? FindUpdate(JsonElement windowsVersions, string familyKey)
    {
        if (windowsVersions.TryGetProperty(familyKey, out var byKb))
        {
            foreach (var update in byKb.EnumerateObject())
            {
                var updateInfo = GetUpdateInfo(update.Value);
                if (updateInfo is not null)
                {
                    return (update.Name, updateInfo.Value.Heading, updateInfo.Value.ReleaseDate);
                }
            }
        }
        foreach (var versionEntry in windowsVersions.EnumerateObject())
        {
            foreach (var update in versionEntry.Value.EnumerateObject())
            {
                var updateInfo = GetUpdateInfo(update.Value);
                if (updateInfo?.OtherVersions.Contains(familyKey, StringComparer.Ordinal) == true)
                {
                    return (update.Name, updateInfo.Value.Heading, updateInfo.Value.ReleaseDate);
                }
            }
        }
        return null;
    }

    private static (string Heading, string ReleaseDate, List<string> OtherVersions)? GetUpdateInfo(JsonElement update)
    {
        if (!update.TryGetProperty("updateInfo", out var info))
        {
            return null;
        }
        var heading = info.TryGetProperty("heading", out var headingProperty) ? headingProperty.GetString() ?? string.Empty : string.Empty;
        var releaseDate = info.TryGetProperty("releaseDate", out var dateProperty) ? dateProperty.GetString() ?? string.Empty : string.Empty;
        var others = new List<string>();
        if (info.TryGetProperty("otherWindowsVersions", out var otherProperty) && otherProperty.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in otherProperty.EnumerateArray())
            {
                var value = item.GetString();
                if (!string.IsNullOrEmpty(value))
                {
                    others.Add(value);
                }
            }
        }
        return (heading, releaseDate, others);
    }

    private static uint ParseRevision(string version)
    {
        var token = version.Split(' ')[0];
        var parts = token.Split('.');
        return parts.Length >= 4 && uint.TryParse(parts[3], out var revision) ? revision : 0;
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("KrnlOffsetGenerator/1.0");
        return client;
    }
}
