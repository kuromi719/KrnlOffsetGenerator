namespace KrnlOffsetGenerator.Core;

public static class BuildFamilies
{
    public static IReadOnlyList<BuildFamily> Windows11 { get; } = new List<BuildFamily>
    {
        new("21H2", 22000, "x64", "11-21H2"),
        new("22H2", 22621, "x64", "11-22H2"),
        new("23H2", 22631, "x64", "11-23H2"),
        new("24H2", 26100, "x64", "11-24H2"),
        new("25H2", 26200, "x64", "11-25H2"),
        new("26H1", 28000, "x64", "11-26H1")
    };
}
