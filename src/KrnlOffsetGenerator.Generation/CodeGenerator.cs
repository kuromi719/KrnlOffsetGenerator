using System.Text;
using KrnlOffsetGenerator.Core;

namespace KrnlOffsetGenerator.Generation;

public sealed record GeneratedHeader(string Content, IReadOnlyList<string> Warnings);

public static class CodeGenerator
{
    public static GeneratedHeader Generate(IReadOnlyList<OffsetProfile> profiles, IReadOnlyList<OffsetDefinition> selected)
    {
        if (profiles.Count == 0)
        {
            throw new InvalidOperationException("No profiles available to generate");
        }
        if (selected.Count == 0)
        {
            throw new InvalidOperationException("No offsets selected to generate");
        }
        var warnings = new List<string>();
        foreach (var profile in profiles)
        {
            warnings.AddRange(ProfileBuilder.Validate(profile, selected));
        }
        var builder = new StringBuilder();
        builder.AppendLine("#pragma once");
        builder.AppendLine();
        builder.AppendLine("#include <stddef.h>");
        builder.AppendLine("#include <stdint.h>");
        builder.AppendLine();
        builder.AppendLine("typedef struct KRNL_KERNEL_OFFSETS {");
        foreach (var definition in selected)
        {
            builder.AppendLine($"    uint32_t {definition.FieldName};");
        }
        builder.AppendLine("} KRNL_KERNEL_OFFSETS;");
        builder.AppendLine();
        builder.AppendLine("typedef struct KRNL_KERNEL_OFFSETS_PROFILE {");
        builder.AppendLine("    const char *label;");
        builder.AppendLine("    const char *kb;");
        builder.AppendLine("    const char *release_version;");
        builder.AppendLine("    uint32_t build_number;");
        builder.AppendLine("    uint32_t revision;");
        builder.AppendLine("    KRNL_KERNEL_OFFSETS offsets;");
        builder.AppendLine("} KRNL_KERNEL_OFFSETS_PROFILE;");
        foreach (var profile in profiles)
        {
            builder.AppendLine();
            builder.AppendLine($"static const KRNL_KERNEL_OFFSETS_PROFILE krnl_profile_{ProfileBuilder.SanitizeLabel(profile.Label)} = {{");
            builder.AppendLine($"    \"{Escape(profile.Label)}\",");
            builder.AppendLine($"    \"{Escape(profile.Kb)}\",");
            builder.AppendLine($"    \"{Escape(profile.ReleaseVersion)}\",");
            builder.AppendLine($"    {profile.BuildNumber},");
            builder.AppendLine($"    {profile.Revision},");
            builder.AppendLine("    {");
            for (var i = 0; i < selected.Count; i++)
            {
                var value = profile.Offsets.TryGetValue(selected[i].Id, out var offset) ? offset : null;
                var suffix = i + 1 < selected.Count ? "," : string.Empty;
                builder.AppendLine($"        {FormatValue(value)}{suffix}");
            }
            builder.AppendLine("    }");
            builder.AppendLine("};");
        }
        builder.AppendLine();
        builder.AppendLine("static const KRNL_KERNEL_OFFSETS_PROFILE *const krnl_profiles[] = {");
        foreach (var profile in profiles)
        {
            builder.AppendLine($"    &krnl_profile_{ProfileBuilder.SanitizeLabel(profile.Label)},");
        }
        builder.AppendLine("};");
        builder.AppendLine();
        builder.AppendLine("static const size_t krnl_profile_count = sizeof(krnl_profiles) / sizeof(krnl_profiles[0]);");
        builder.AppendLine();
        builder.AppendLine("static __inline const KRNL_KERNEL_OFFSETS_PROFILE *KrnlFindProfileByBuild(uint32_t build_number) {");
        builder.AppendLine("    const KRNL_KERNEL_OFFSETS_PROFILE *best_le_profile = NULL;");
        builder.AppendLine("    size_t index;");
        builder.AppendLine("    for (index = 0; index < krnl_profile_count; ++index) {");
        builder.AppendLine("        uint32_t prof_build = krnl_profiles[index]->build_number;");
        builder.AppendLine("        if (prof_build == build_number) {");
        builder.AppendLine("            return krnl_profiles[index];");
        builder.AppendLine("        }");
        builder.AppendLine("        if (prof_build < build_number &&");
        builder.AppendLine("            (best_le_profile == NULL || prof_build > best_le_profile->build_number)) {");
        builder.AppendLine("            best_le_profile = krnl_profiles[index];");
        builder.AppendLine("        }");
        builder.AppendLine("    }");
        builder.AppendLine("    if (best_le_profile != NULL) {");
        builder.AppendLine("        return best_le_profile;");
        builder.AppendLine("    }");
        builder.AppendLine("    return krnl_profiles[0];");
        builder.AppendLine("}");
        return new GeneratedHeader(builder.ToString(), warnings);
    }

    private static string FormatValue(uint? value) => value is null ? "0" : $"0x{value.Value:X}";

    private static string Escape(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
}
