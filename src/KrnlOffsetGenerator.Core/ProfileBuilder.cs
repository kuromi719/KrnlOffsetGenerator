namespace KrnlOffsetGenerator.Core;

public static class ProfileBuilder
{
    public static IReadOnlyList<OffsetProfile> BuildProfiles(IEnumerable<BuildExtractionResult> results)
    {
        var byBuild = new Dictionary<uint, OffsetProfile>();
        foreach (var result in results)
        {
            if (result.Profile is null)
            {
                continue;
            }
            var profile = result.Profile;
            if (!byBuild.TryGetValue(profile.BuildNumber, out var existing) || profile.Revision > existing.Revision)
            {
                byBuild[profile.BuildNumber] = profile;
            }
        }
        return byBuild.Values.OrderBy(p => p.BuildNumber).ToList();
    }

    public static IReadOnlyList<string> Validate(OffsetProfile profile, IReadOnlyList<OffsetDefinition> selected)
    {
        var warnings = new List<string>();
        foreach (var definition in selected)
        {
            if (!profile.Offsets.TryGetValue(definition.Id, out var value) || value is null)
            {
                warnings.Add($"{profile.Label} ({profile.ReleaseVersion}): {definition.FieldPath} not present in PDB");
            }
        }
        return warnings;
    }

    public static string SanitizeLabel(string label)
    {
        var chars = label.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray();
        return new string(chars).Trim('_');
    }
}
