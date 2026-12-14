namespace KrnlOffsetGenerator.Core;

public enum OffsetTier
{
    Basic,
    Advanced
}

public enum OffsetCategory
{
    EProcess,
    KProcess,
    EThread,
    KThread,
    KTrapFrame,
    Kprcb,
    Peb,
    MmVadShort,
    HandleTable,
    ObjectHeader,
    Token
}

public enum ResolutionKind
{
    DirectField,
    TrapFrameField
}

public sealed record OffsetDefinition(
    string Id,
    string FieldName,
    string SearchName,
    string RootStruct,
    string FieldPath,
    OffsetCategory Category,
    OffsetTier Tier,
    bool Critical,
    ResolutionKind Resolution,
    string Description);

public sealed record BuildFamily(
    string VersionLabel,
    int BuildNumber,
    string Architecture,
    string WinbindexKey)
{
    public string DisplayName => $"Windows 11 {VersionLabel} ({BuildNumber}) x64";
    public string ProfileLabel => $"win11-{VersionLabel.ToLowerInvariant()}";
}

public sealed class OffsetProfile
{
    public required string Label { get; init; }
    public required string Kb { get; init; }
    public required string ReleaseVersion { get; init; }
    public required uint BuildNumber { get; init; }
    public required uint Revision { get; init; }
    public required string Architecture { get; init; }
    public string PdbSignature { get; init; } = string.Empty;
    public string SourceTitle { get; init; } = string.Empty;
    public Dictionary<string, uint?> Offsets { get; init; } = new(StringComparer.Ordinal);
}

public sealed class BuildExtractionResult
{
    public required BuildFamily Family { get; init; }
    public OffsetProfile? Profile { get; set; }
    public string Status { get; set; } = string.Empty;
    public List<string> Messages { get; init; } = new();
}

public sealed record PipelineProgress(
    BuildFamily Family,
    string Stage,
    int Percent,
    string Message);
