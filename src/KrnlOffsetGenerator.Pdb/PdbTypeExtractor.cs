using System.Buffers.Binary;
using System.Text;
using KrnlOffsetGenerator.Core;

namespace KrnlOffsetGenerator.Pdb;

public sealed class PdbTypeExtractor : IDisposable
{
    private const ushort KindModifier = 0x1001;
    private const ushort KindPointer = 0x1002;
    private const ushort KindFieldList = 0x1203;
    private const ushort KindStructure = 0x1505;
    private const ushort KindUnion = 0x1506;
    private const ushort SubMember = 0x150D;
    private const ushort SubBitField = 0x1510;
    private const ushort SubStaticMember = 0x150E;
    private const ushort SubBaseClass = 0x1519;

    private sealed record TypeRecord(ushort Kind, int BodyOffset, int BodyLength);

    private sealed record StructInfo(uint Index, uint FieldList, long Size, string Name);

    private sealed record MemberInfo(string Name, uint TypeId, uint Offset);

    private byte[] _tpi = Array.Empty<byte>();
    private readonly Dictionary<uint, TypeRecord> _records = new();
    private readonly Dictionary<string, uint> _definitionByName = new(StringComparer.Ordinal);
    private readonly Dictionary<uint, StructInfo> _structs = new();
    private readonly Dictionary<uint, IReadOnlyList<MemberInfo>> _fieldListCache = new();

    public Dictionary<string, uint?> Extract(string pePath, string pdbPath, IReadOnlyList<OffsetDefinition> definitions)
    {
        Load(pdbPath);
        var results = new Dictionary<string, uint?>(StringComparer.Ordinal);
        foreach (var definition in definitions)
        {
            results[definition.Id] = Resolve(definition);
        }
        return results;
    }

    public void Dispose()
    {
        GC.SuppressFinalize(this);
    }

    private uint? Resolve(OffsetDefinition definition)
    {
        if (definition.Resolution == ResolutionKind.TrapFrameField)
        {
            return ResolveTrapFrameField(definition.SearchName);
        }
        if (!_definitionByName.TryGetValue(definition.RootStruct, out var root))
        {
            return null;
        }
        var found = FindField(root, definition.SearchName, 0, 0);
        return found?.Offset;
    }

    private uint? ResolveTrapFrameField(string fieldName)
    {
        if (!_definitionByName.TryGetValue("_KTHREAD", out var root))
        {
            return null;
        }
        var trapFrame = FindField(root, "TrapFrame", 0, 0);
        if (trapFrame is null)
        {
            return null;
        }
        var pointed = FollowToStruct(trapFrame.Value.TypeId);
        if (pointed is null)
        {
            return null;
        }
        var field = FindField(pointed.Value, fieldName, 0, 0);
        if (field is null)
        {
            return null;
        }
        return field.Value.Offset;
    }

    private (uint Offset, uint TypeId)? FindField(uint structIndex, string fieldName, uint baseOffset, int depth)
    {
        if (depth > 8 || !_structs.TryGetValue(structIndex, out var info) || info.FieldList == 0)
        {
            return null;
        }
        var members = FieldList(info.FieldList);
        foreach (var member in members)
        {
            if (string.Equals(member.Name, fieldName, StringComparison.Ordinal))
            {
                return (baseOffset + member.Offset, member.TypeId);
            }
        }
        foreach (var member in members)
        {
            var nested = FollowToStruct(member.TypeId);
            if (nested is not null && nested.Value != structIndex)
            {
                var found = FindField(nested.Value, fieldName, baseOffset + member.Offset, depth + 1);
                if (found is not null)
                {
                    return found;
                }
            }
        }
        return null;
    }

    private uint? FollowToStruct(uint typeId)
    {
        var current = typeId;
        for (var hop = 0; hop < 6; hop++)
        {
            if (!_records.TryGetValue(current, out var record))
            {
                return null;
            }
            if (record.Kind == KindStructure || record.Kind == KindUnion)
            {
                return ResolveDefinition(current);
            }
            if (record.Kind == KindPointer || record.Kind == KindModifier)
            {
                if (record.BodyLength < 4)
                {
                    return null;
                }
                current = ReadU32(_tpi, record.BodyOffset);
                continue;
            }
            return null;
        }
        return null;
    }

    private uint ResolveDefinition(uint structIndex)
    {
        if (_structs.TryGetValue(structIndex, out var info) && info.FieldList != 0 && info.Size > 0)
        {
            return structIndex;
        }
        if (_structs.TryGetValue(structIndex, out var forward) && _definitionByName.TryGetValue(forward.Name, out var definition))
        {
            return definition;
        }
        return structIndex;
    }

    private IReadOnlyList<MemberInfo> FieldList(uint fieldListIndex)
    {
        if (_fieldListCache.TryGetValue(fieldListIndex, out var cached))
        {
            return cached;
        }
        var members = new List<MemberInfo>();
        if (_records.TryGetValue(fieldListIndex, out var record) && record.Kind == KindFieldList)
        {
            var body = _tpi.AsSpan(record.BodyOffset, record.BodyLength);
            var pos = 0;
            while (pos + 2 <= body.Length)
            {
                var kind = BinaryPrimitives.ReadUInt16LittleEndian(body[pos..]);
                pos += 2;
                if (kind == SubMember)
                {
                    if (pos + 6 > body.Length)
                    {
                        break;
                    }
                    pos += 2;
                    var typeId = BinaryPrimitives.ReadUInt32LittleEndian(body[pos..]);
                    pos += 4;
                    var offset = ReadNumericLeaf(body, ref pos);
                    var name = ReadName(body, ref pos);
                    members.Add(new MemberInfo(name, typeId, (uint)offset));
                }
                else if (kind == SubBitField)
                {
                    if (pos + 8 > body.Length)
                    {
                        break;
                    }
                    pos += 2;
                    var typeId = BinaryPrimitives.ReadUInt32LittleEndian(body[pos..]);
                    pos += 4;
                    pos += 2;
                    var name = ReadName(body, ref pos);
                    members.Add(new MemberInfo(name, typeId, 0));
                }
                else if (kind == SubStaticMember)
                {
                    if (pos + 6 > body.Length)
                    {
                        break;
                    }
                    pos += 2;
                    var typeId = BinaryPrimitives.ReadUInt32LittleEndian(body[pos..]);
                    pos += 4;
                    var name = ReadName(body, ref pos);
                    members.Add(new MemberInfo(name, typeId, 0));
                }
                else if (kind == SubBaseClass)
                {
                    if (pos + 6 > body.Length)
                    {
                        break;
                    }
                    pos += 2;
                    var typeId = BinaryPrimitives.ReadUInt32LittleEndian(body[pos..]);
                    pos += 4;
                    var offset = ReadNumericLeaf(body, ref pos);
                    var name = ReadName(body, ref pos);
                    members.Add(new MemberInfo(name, typeId, (uint)offset));
                }
                else
                {
                    break;
                }
                pos = (pos + 3) & ~3;
            }
        }
        _fieldListCache[fieldListIndex] = members;
        return members;
    }

    private void Load(string pdbPath)
    {
        _records.Clear();
        _definitionByName.Clear();
        _structs.Clear();
        _fieldListCache.Clear();
        var data = File.ReadAllBytes(pdbPath);
        var magic = Encoding.ASCII.GetString(data, 0, 24);
        if (!magic.StartsWith("Microsoft C/C++ MSF", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Not a PDB file: {pdbPath}");
        }
        var blockSize = ReadU32(data, 32);
        var directoryBytes = ReadU32(data, 44);
        var blockMapBlock = ReadU32(data, 52);
        var directory = ReadStreamDirectory(data, blockSize, directoryBytes, blockMapBlock);
        var streamCount = ReadU32(directory, 0);
        var streamSizes = new uint[streamCount];
        for (var i = 0; i < streamCount; i++)
        {
            streamSizes[i] = ReadU32(directory, 4 + (uint)i * 4);
        }
        var blocksOffset = 4 + (uint)streamCount * 4;
        var tpiBlocks = new List<uint>();
        var cursor = blocksOffset;
        for (var i = 0; i < streamCount; i++)
        {
            var size = streamSizes[i];
            var blockCount = size == 0xFFFFFFFF ? 0 : (size + blockSize - 1) / blockSize;
            if (i == 2)
            {
                for (var b = 0; b < blockCount; b++)
                {
                    tpiBlocks.Add(ReadU32(directory, cursor + (uint)b * 4));
                }
            }
            cursor += (uint)blockCount * 4;
        }
        var tpiStream = new byte[streamSizes[2]];
        var written = 0;
        foreach (var block in tpiBlocks)
        {
            var count = (int)Math.Min(blockSize, (uint)tpiStream.Length - (uint)written);
            if (count <= 0)
            {
                break;
            }
            Array.Copy(data, (long)block * blockSize, tpiStream, written, count);
            written += count;
        }
        _tpi = tpiStream;
        if (_tpi.Length < 56)
        {
            throw new InvalidOperationException("PDB TPI stream is too small");
        }
        var headerSize = ReadU32(_tpi, 4);
        var typeBegin = ReadU32(_tpi, 8);
        var pos = (int)headerSize;
        var index = typeBegin;
        while (pos + 4 <= _tpi.Length)
        {
            var recordLength = BinaryPrimitives.ReadUInt16LittleEndian(_tpi.AsSpan(pos));
            var kind = BinaryPrimitives.ReadUInt16LittleEndian(_tpi.AsSpan(pos + 2));
            if (recordLength < 2 || pos + 2 + recordLength > _tpi.Length)
            {
                break;
            }
            _records[index] = new TypeRecord(kind, pos + 4, recordLength - 2);
            if (kind == KindStructure || kind == KindUnion)
            {
                var info = ParseStruct(index, pos + 4, recordLength - 2);
                if (info is not null)
                {
                    _structs[index] = info;
                    if (info.FieldList != 0 && info.Size > 0 && !string.IsNullOrEmpty(info.Name))
                    {
                        _definitionByName.TryAdd(info.Name, index);
                    }
                }
            }
            pos += 2 + recordLength;
            index++;
        }
    }

    private StructInfo? ParseStruct(uint index, int bodyOffset, int bodyLength)
    {
        if (bodyLength < 18)
        {
            return null;
        }
        var body = _tpi.AsSpan(bodyOffset, bodyLength);
        var fieldList = BinaryPrimitives.ReadUInt32LittleEndian(body[4..]);
        var pos = 16;
        var size = ReadNumericLeaf(body, ref pos);
        var name = ReadName(body, ref pos);
        return new StructInfo(index, fieldList, size, name);
    }

    private static byte[] ReadStreamDirectory(byte[] data, uint blockSize, uint directoryBytes, uint blockMapBlock)
    {
        var directoryBlockCount = (directoryBytes + blockSize - 1) / blockSize;
        var mapOffset = (long)blockMapBlock * blockSize;
        var directory = new byte[directoryBytes];
        var written = 0;
        for (var i = 0; i < directoryBlockCount; i++)
        {
            var block = ReadU32(data, (int)(mapOffset + (long)i * 4));
            var count = (int)Math.Min(blockSize, directoryBytes - (uint)written);
            Array.Copy(data, (long)block * blockSize, directory, written, count);
            written += count;
        }
        return directory;
    }

    private static long ReadNumericLeaf(ReadOnlySpan<byte> buffer, ref int pos)
    {
        if (pos + 2 > buffer.Length)
        {
            return 0;
        }
        var code = BinaryPrimitives.ReadUInt16LittleEndian(buffer[pos..]);
        pos += 2;
        if (code < 0x8000)
        {
            return code;
        }
        switch (code)
        {
            case 0x8000:
                if (pos >= buffer.Length) return 0;
                return buffer[pos++];
            case 0x8001:
                if (pos + 2 > buffer.Length) return 0;
                var shortValue = BinaryPrimitives.ReadInt16LittleEndian(buffer[pos..]);
                pos += 2;
                return shortValue;
            case 0x8002:
            case 0x8003:
            case 0x8004:
                if (pos + 4 > buffer.Length) return 0;
                var intValue = BinaryPrimitives.ReadInt32LittleEndian(buffer[pos..]);
                pos += 4;
                return code == 0x8003 ? intValue : (uint)intValue;
            case 0x8009:
                if (pos + 8 > buffer.Length) return 0;
                var longValue = BinaryPrimitives.ReadInt64LittleEndian(buffer[pos..]);
                pos += 8;
                return longValue;
            case 0x800A:
                if (pos + 8 > buffer.Length) return 0;
                var ulongValue = BinaryPrimitives.ReadUInt64LittleEndian(buffer[pos..]);
                pos += 8;
                return (long)ulongValue;
            default:
                return 0;
        }
    }

    private static string ReadName(ReadOnlySpan<byte> buffer, ref int pos)
    {
        var start = pos;
        while (pos < buffer.Length && buffer[pos] != 0)
        {
            pos++;
        }
        var name = Encoding.ASCII.GetString(buffer[start..pos]);
        if (pos < buffer.Length)
        {
            pos++;
        }
        return name;
    }

    private static uint ReadU32(byte[] buffer, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(offset));

    private static uint ReadU32(byte[] buffer, uint offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan((int)offset));
}
