using KrnlOffsetGenerator.Core;
using KrnlOffsetGenerator.Generation;
using KrnlOffsetGenerator.Pdb;
using KrnlOffsetGenerator.Remote;

var failures = 0;
void Check(bool condition, string name)
{
    Console.WriteLine((condition ? "PASS " : "FAIL ") + name);
    if (!condition)
    {
        failures++;
    }
}

if (args.Length >= 1 && args[0] == "extract-symbol")
{
    var pePath = args[1];
    var peInfo = PeInspector.Parse(pePath);
    Console.WriteLine($"Machine=0x{peInfo.Machine:X} X64={peInfo.IsX64} FileVersion={peInfo.FileVersion} Build={peInfo.BuildNumber}.{peInfo.Revision}");
    Console.WriteLine($"PDB={peInfo.PdbName} GuidAge={peInfo.PdbGuidAge}");
    var progress = new ConsoleProgress();
    var pdbPath = await new SymbolDownloader().GetPdbAsync(peInfo, progress, CancellationToken.None);
    Console.WriteLine($"PDB local={pdbPath} Size={new FileInfo(pdbPath).Length}");
    using var extractor = new PdbTypeExtractor();
    var offsets = extractor.Extract(pePath, pdbPath, OffsetRegistry.All);
    foreach (var definition in OffsetRegistry.All)
    {
        var value = offsets[definition.Id];
        Console.WriteLine($"{definition.Tier} {definition.Id} {definition.FieldPath} = {(value is null ? "MISSING" : $"0x{value.Value:X}")}");
    }
    var coreFound = OffsetRegistry.Basic.Count(d => offsets[d.Id] is not null);
    Console.WriteLine($"Core found {coreFound}/{OffsetRegistry.Basic.Count}");
    return coreFound == OffsetRegistry.Basic.Count ? 0 : 2;
}

if (args.Length >= 3 && args[0] == "extract")
{
    using var extractor = new PdbTypeExtractor();
    var offsets = extractor.Extract(args[1], args[2], OffsetRegistry.All);
    foreach (var definition in OffsetRegistry.All)
    {
        var value = offsets[definition.Id];
        Console.WriteLine($"{definition.Tier} {definition.Id} = {(value is null ? "MISSING" : $"0x{value.Value:X}")}");
    }
    return 0;
}

if (args.Length >= 5 && args[0] == "generate")
{
    var pePath = args[1];
    var outputPath = args[2];
    var tier = args[3];
    var kb = args[4];
    var peInfo = PeInspector.Parse(pePath);
    var pdbPath = await new SymbolDownloader().GetPdbAsync(peInfo, new ConsoleProgress(), CancellationToken.None);
    var definitions = tier == "advanced" ? OffsetRegistry.All : OffsetRegistry.Basic;
    using var extractor = new PdbTypeExtractor();
    var offsets = extractor.Extract(pePath, pdbPath, definitions);
    var family = BuildFamilies.Windows11.FirstOrDefault(f => f.BuildNumber == peInfo.BuildNumber);
    var profile = new OffsetProfile
    {
        Label = family?.ProfileLabel ?? $"win11-{peInfo.BuildNumber}",
        Kb = kb,
        ReleaseVersion = $"{peInfo.BuildNumber}.{peInfo.Revision}",
        BuildNumber = peInfo.BuildNumber,
        Revision = peInfo.Revision,
        Architecture = "x64",
        PdbSignature = peInfo.PdbGuidAge,
        Offsets = offsets
    };
    var generated = CodeGenerator.Generate(new[] { profile }, definitions);
    var directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
    if (!string.IsNullOrEmpty(directory))
    {
        Directory.CreateDirectory(directory);
    }
    File.WriteAllText(outputPath, generated.Content);
    Console.WriteLine($"Wrote {outputPath} warnings={generated.Warnings.Count}");
    foreach (var warning in generated.Warnings)
    {
        Console.WriteLine("WARNING " + warning);
    }
    Console.WriteLine(generated.Content);
    return generated.Warnings.Count == 0 ? 0 : 2;
}

if (args.Length >= 2 && args[0] == "remote-all")
{
    var outputPath = args[1];
    var source = new WinbindexSource();
    var downloader = new FileDownloader();
    var symbolDownloader = new SymbolDownloader();
    var results = new List<BuildExtractionResult>();
    foreach (var family in BuildFamilies.Windows11)
    {
        var result = new BuildExtractionResult { Family = family, Status = "Running" };
        results.Add(result);
        Console.WriteLine($"[{family.VersionLabel} {family.BuildNumber}] Querying Winbindex kernel index");
        try
        {
            var update = await source.FindLatestAsync(family, CancellationToken.None);
            Console.WriteLine($"[{family.VersionLabel}] Latest kernel {update.FileVersion} ({update.Kb}) title={update.Title}");
            Console.WriteLine($"[{family.VersionLabel}] Download URL {update.DownloadUrl}");
            var buildDirectory = CachePaths.BuildDirectory(family.BuildNumber, family.VersionLabel, update.Kb);
            var kernelPath = Path.Combine(buildDirectory, "ntoskrnl.exe");
            await downloader.DownloadAsync(update.DownloadUrl, kernelPath, new ConsoleProgress(), CancellationToken.None);
            var hash = FileDownloader.ComputeSha256(kernelPath);
            Console.WriteLine($"[{family.VersionLabel}] Kernel downloaded {new FileInfo(kernelPath).Length / 1048576} MB sha256={hash}");
            if (!string.Equals(hash, update.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Kernel binary hash mismatch, expected {update.Sha256}, got {hash}");
            }
            var peInfo = PeInspector.Parse(kernelPath);
            Console.WriteLine($"[{family.VersionLabel}] Kernel {peInfo.FileVersion} machine=0x{peInfo.Machine:X} pdb={peInfo.PdbName} {peInfo.PdbGuidAge}");
            if (!peInfo.IsX64)
            {
                throw new InvalidOperationException($"Kernel image is not x64 (machine 0x{peInfo.Machine:X})");
            }
            var pdbPath = await symbolDownloader.GetPdbAsync(peInfo, new ConsoleProgress(), CancellationToken.None);
            using var extractor = new PdbTypeExtractor();
            var offsets = extractor.Extract(kernelPath, pdbPath, OffsetRegistry.All);
            var found = OffsetRegistry.All.Count(d => offsets[d.Id] is not null);
            result.Profile = new OffsetProfile
            {
                Label = family.ProfileLabel,
                Kb = update.Kb,
                ReleaseVersion = $"{family.BuildNumber}.{peInfo.Revision}",
                BuildNumber = (uint)family.BuildNumber,
                Revision = peInfo.Revision,
                Architecture = "x64",
                PdbSignature = peInfo.PdbGuidAge,
                SourceTitle = update.Title,
                Offsets = offsets
            };
            result.Status = $"OK {found}/{OffsetRegistry.All.Count} offsets";
            Console.WriteLine($"[{family.VersionLabel}] Extracted {found}/{OffsetRegistry.All.Count} offsets");
            foreach (var definition in OffsetRegistry.All)
            {
                var value = offsets[definition.Id];
                Console.WriteLine($"  {definition.Id} = {(value is null ? "MISSING" : $"0x{value.Value:X}")}");
            }
        }
        catch (Exception ex)
        {
            result.Status = "Failed";
            result.Messages.Add(ex.Message);
            Console.WriteLine($"[{family.VersionLabel}] ERROR {ex}");
        }
    }
    var remoteProfiles = ProfileBuilder.BuildProfiles(results);
    Console.WriteLine($"Profiles: {remoteProfiles.Count}/6");
    if (remoteProfiles.Count == 0)
    {
        return 3;
    }
    var generated = CodeGenerator.Generate(remoteProfiles, OffsetRegistry.All);
    var outDirectory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
    if (!string.IsNullOrEmpty(outDirectory))
    {
        Directory.CreateDirectory(outDirectory);
    }
    File.WriteAllText(outputPath, generated.Content);
    Console.WriteLine($"Wrote {outputPath} warnings={generated.Warnings.Count}");
    foreach (var warning in generated.Warnings)
    {
        Console.WriteLine("WARNING " + warning);
    }
    return remoteProfiles.Count == 6 && generated.Warnings.Count == 0 ? 0 : 2;
}

if (args.Length >= 1 && args[0] == "winbindex")
{
    var family = BuildFamilies.Windows11.First(f => f.BuildNumber == int.Parse(args[1]));
    var source = new WinbindexSource();
    var info = await source.FindLatestAsync(family, CancellationToken.None);
    Console.WriteLine($"{info.Kb} {info.FileVersion} sha256={info.Sha256}");
    Console.WriteLine(info.Title);
    Console.WriteLine(info.DownloadUrl);
    return 0;
}

Check(OffsetRegistry.All.Count == 291, $"registry count is {OffsetRegistry.All.Count}, expected 291");
Check(OffsetRegistry.Basic.Count == 13, $"basic count is {OffsetRegistry.Basic.Count}, expected 13");
Check(OffsetRegistry.Advanced.Count == 278, $"advanced count is {OffsetRegistry.Advanced.Count}, expected 278");
Check(OffsetRegistry.All.Select(d => d.FieldName).Distinct(StringComparer.Ordinal).Count() == OffsetRegistry.All.Count, "output field names are unique");
Check(OffsetRegistry.All.Select(d => d.Id).Distinct(StringComparer.Ordinal).Count() == OffsetRegistry.All.Count, "definition ids are unique");
Check(BuildFamilies.Windows11.Select(f => f.BuildNumber).SequenceEqual(new[] { 22000, 22621, 22631, 26100, 26200, 28000 }), "win11 families order");

var sample22000 = SampleProfile("win11-21h2", "KB5044280", "22000.3260", 22000, 3260, new uint[] { 0x28, 0x388, 0x440, 0x448, 0x550, 0x5A8, 0x5E0, 0x87A, 0x4B8, 0x570, 0x90, 0x168, 0x538 });
var sample26100 = SampleProfile("win11-24h2", "KB5053598", "26100.3476", 26100, 3476, new uint[] { 0x28, 0x158, 0x1D0, 0x1D8, 0x2E0, 0x338, 0x370, 0x5FA, 0x248, 0x300, 0x90, 0x168, 0x578 });
var profiles = ProfileBuilder.BuildProfiles(new[]
{
    new BuildExtractionResult { Family = BuildFamilies.Windows11[3], Profile = sample26100 },
    new BuildExtractionResult { Family = BuildFamilies.Windows11[0], Profile = sample22000 }
});
Check(profiles.Count == 2 && profiles[0].BuildNumber == 22000, "profiles sorted by build");

var basicHeader = CodeGenerator.Generate(profiles, OffsetRegistry.Basic);
Check(basicHeader.Content.Contains("uint32_t UniqueProcessId;"), "basic header has UniqueProcessId");
Check(!basicHeader.Content.Contains("SessionProcessLinks"), "basic header excludes advanced fields");
Check(!basicHeader.Content.Contains("//"), "basic header has no line comments");
Check(!basicHeader.Content.Contains("/*"), "basic header has no block comments");
Check(basicHeader.Content.Contains("0x1D0"), "basic header has 24H2 UniqueProcessId 0x1D0");
Check(basicHeader.Content.Contains("&krnl_profile_win11_21h2"), "basic header lists 21H2 profile pointer");
Check(basicHeader.Content.Contains("return krnl_profiles[0];"), "basic header fallback is first profile");

var advancedHeader = CodeGenerator.Generate(profiles, OffsetRegistry.All);
Check(advancedHeader.Content.Contains("uint32_t SessionProcessLinks;"), "advanced header has SessionProcessLinks");
Check(advancedHeader.Content.Contains("uint32_t Rsp;"), "advanced header has Rsp");
Check(advancedHeader.Warnings.Count == profiles.Count * OffsetRegistry.Advanced.Count, "advanced warns for missing synthetic fields");

var peInfoOk = false;
try
{
    var parsed = PeInspector.Parse(typeof(object).Assembly.Location);
    peInfoOk = !string.IsNullOrEmpty(parsed.PdbName);
}
catch (InvalidOperationException ex)
{
    peInfoOk = ex.Message.Contains("RSDS", StringComparison.Ordinal);
}
Check(peInfoOk, "PE parser reads a managed assembly");

Console.WriteLine(failures == 0 ? "ALL TESTS PASSED" : $"{failures} TESTS FAILED");
return failures;

static OffsetProfile SampleProfile(string label, string kb, string releaseVersion, uint build, uint revision, uint[] values)
{
    var profile = new OffsetProfile
    {
        Label = label,
        Kb = kb,
        ReleaseVersion = releaseVersion,
        BuildNumber = build,
        Revision = revision,
        Architecture = "x64"
    };
    var basic = OffsetRegistry.Basic;
    for (var i = 0; i < basic.Count; i++)
    {
        profile.Offsets[basic[i].Id] = values[i];
    }
    return profile;
}

sealed class ConsoleProgress : IDownloadProgress
{
    public void Report(int percent, string message)
    {
        Console.WriteLine($"[{percent}%] {message}");
    }
}
