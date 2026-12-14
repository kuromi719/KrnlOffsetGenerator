namespace KrnlOffsetGenerator.Remote;

public static class CachePaths
{
    public static string Root => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "KrnlOffsetGenerator",
        "cache");

    public static string BuildDirectory(int buildNumber, string versionLabel, string kb) =>
        Path.Combine(Root, $"{buildNumber}_{versionLabel}_{kb}");

    public static string SymbolsRoot => Path.Combine(Root, "symbols");

    public static string SymbolFile(string pdbName, string guidAge) =>
        Path.Combine(SymbolsRoot, pdbName, guidAge, pdbName);
}
