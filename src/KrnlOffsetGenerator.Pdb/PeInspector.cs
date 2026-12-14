using System.Diagnostics;
using System.Text;

namespace KrnlOffsetGenerator.Pdb;

public sealed record PeInfo(
    string Path,
    ushort Machine,
    string FileVersion,
    uint BuildNumber,
    uint Revision,
    string PdbName,
    string PdbGuidAge)
{
    public bool IsX64 => Machine == 0x8664;
}

public static class PeInspector
{
    public static PeInfo Parse(string pePath)
    {
        var bytes = File.ReadAllBytes(pePath);
        ushort machine;
        string pdbName;
        string guidAge;
        using (var reader = new BinaryReader(new MemoryStream(bytes)))
        {
            if (bytes.Length < 0x40 || reader.ReadUInt16() != 0x5A4D)
            {
                throw new InvalidOperationException($"Not a PE file: {pePath}");
            }
            reader.BaseStream.Position = 0x3C;
            var peOffset = reader.ReadInt32();
            reader.BaseStream.Position = peOffset;
            if (reader.ReadUInt32() != 0x00004550)
            {
                throw new InvalidOperationException($"PE signature missing: {pePath}");
            }
            machine = reader.ReadUInt16();
            var sectionCount = reader.ReadUInt16();
            reader.BaseStream.Position += 12;
            var optionalSize = reader.ReadUInt16();
            reader.BaseStream.Position += 2;
            var optionalStart = (int)reader.BaseStream.Position;
            var magic = reader.ReadUInt16();
            var dataDirectoryOffset = magic == 0x20B ? optionalStart + 112 : optionalStart + 96;
            reader.BaseStream.Position = dataDirectoryOffset + 6 * 8;
            var debugRva = reader.ReadUInt32();
            var debugSize = reader.ReadUInt32();
            var sectionsStart = optionalStart + optionalSize;
            var sections = new List<(uint VirtualAddress, uint VirtualSize, uint RawOffset)>();
            for (var i = 0; i < sectionCount; i++)
            {
                reader.BaseStream.Position = sectionsStart + i * 40 + 8;
                var virtualSize = reader.ReadUInt32();
                var virtualAddress = reader.ReadUInt32();
                reader.BaseStream.Position += 4;
                var rawOffset = reader.ReadUInt32();
                sections.Add((virtualAddress, virtualSize, rawOffset));
            }
            uint RvaToOffset(uint rva)
            {
                foreach (var section in sections)
                {
                    var span = Math.Max(section.VirtualSize, 1u);
                    if (rva >= section.VirtualAddress && rva < section.VirtualAddress + span)
                    {
                        return section.RawOffset + (rva - section.VirtualAddress);
                    }
                }
                return rva;
            }
            pdbName = string.Empty;
            guidAge = string.Empty;
            if (debugRva != 0 && debugSize >= 28)
            {
                var debugOffset = RvaToOffset(debugRva);
                var entryCount = debugSize / 28;
                for (var i = 0; i < entryCount && string.IsNullOrEmpty(pdbName); i++)
                {
                    reader.BaseStream.Position = debugOffset + i * 28;
                    reader.BaseStream.Position += 12;
                    var type = reader.ReadUInt32();
                    reader.BaseStream.Position += 8;
                    var rawDataOffset = reader.ReadUInt32();
                    if (type != 2)
                    {
                        continue;
                    }
                    reader.BaseStream.Position = rawDataOffset;
                    var signature = reader.ReadUInt32();
                    if (signature != 0x53445352)
                    {
                        continue;
                    }
                    var guidBytes = reader.ReadBytes(16);
                    var age = reader.ReadUInt32();
                    var pdbBytes = new List<byte>();
                    int current;
                    while ((current = reader.ReadByte()) != 0)
                    {
                        pdbBytes.Add((byte)current);
                    }
                    pdbName = Path.GetFileName(Encoding.ASCII.GetString(pdbBytes.ToArray()));
                    guidAge = FormatGuid(guidBytes) + age.ToString("X");
                }
            }
        }
        if (string.IsNullOrEmpty(pdbName) || string.IsNullOrEmpty(guidAge))
        {
            throw new InvalidOperationException($"CodeView RSDS record not found: {pePath}");
        }
        var versionInfo = FileVersionInfo.GetVersionInfo(pePath);
        var fileVersion = versionInfo.FileVersion ?? string.Empty;
        var parts = fileVersion.Split(' ')[0].Split('.');
        uint buildNumber = 0;
        uint revision = 0;
        if (parts.Length >= 4)
        {
            uint.TryParse(parts[2], out buildNumber);
            uint.TryParse(parts[3], out revision);
        }
        return new PeInfo(pePath, machine, fileVersion, buildNumber, revision, pdbName, guidAge);
    }

    private static string FormatGuid(byte[] bytes)
    {
        var part1 = BitConverter.ToUInt32(bytes, 0).ToString("X8");
        var part2 = BitConverter.ToUInt16(bytes, 4).ToString("X4");
        var part3 = BitConverter.ToUInt16(bytes, 6).ToString("X4");
        var part4 = BitConverter.ToString(bytes, 8, 8).Replace("-", string.Empty);
        return part1 + part2 + part3 + part4;
    }
}
