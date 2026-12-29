using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Rewind.Pc;

internal readonly record struct CheatWrite(ushort Address, byte Value, bool IsFc = false);

internal sealed record CheatOption(string Label, CheatWrite[] Writes);

internal sealed record CheatGroup(string Name, CheatOption[] Options);

internal sealed record CheatPack(string Stem, CheatGroup[] Groups);

internal sealed record SharedCheatPlan(string Summary, CheatWrite[] Writes);

internal static class SharedCheatProtocol
{
    internal const int PacketSize = GameLink.SnapshotPacketSize;
    private const int HeaderSize = 8;
    private const int RecordSize = 3;
    internal const int MaxWrites = (PacketSize - HeaderSize) / RecordSize;

    public static byte[] Encode(bool cartridge, IReadOnlyList<CheatWrite>? writes)
    {
        var count = writes?.Count ?? 0;
        if (count > MaxWrites)
            throw new InvalidDataException("联机金手指配置过大，请减少启用的效果。");
        var packet = new byte[PacketSize];
        "RWC1"u8.CopyTo(packet);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(4), (ushort)count);
        packet[6] = cartridge ? (byte)1 : (byte)0;
        for (var index = 0; index < count; index++)
        {
            var write = writes![index];
            if ((!cartridge && write.IsFc) || (cartridge && !write.IsFc) || (cartridge && write.Address > 0x27ff))
                throw new InvalidDataException("金手指内存地址与游戏机种不匹配。");
            var offset = HeaderSize + index * RecordSize;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(offset), write.Address);
            packet[offset + 2] = write.Value;
        }
        return packet;
    }

    public static CheatWrite[] Decode(byte[] packet, bool cartridge)
    {
        if (packet.Length != PacketSize || !packet.AsSpan(0, 4).SequenceEqual("RWC1"u8) ||
            packet[6] != (cartridge ? 1 : 0) || packet[7] != 0)
            throw new InvalidDataException("联机金手指配置无效，请更新客户端后重试。");
        var count = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(4));
        if (count > MaxWrites)
            throw new InvalidDataException("联机金手指配置过大，已拒绝连接。");
        var writes = new CheatWrite[count];
        for (var index = 0; index < count; index++)
        {
            var offset = HeaderSize + index * RecordSize;
            var address = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(packet.AsSpan(offset));
            if (cartridge && address > 0x27ff)
                throw new InvalidDataException("联机 FC 金手指地址无效。");
            writes[index] = new CheatWrite(address, packet[offset + 2], cartridge);
        }
        if (packet.AsSpan(HeaderSize + count * RecordSize).IndexOfAnyExcept((byte)0) >= 0)
            throw new InvalidDataException("联机金手指配置包含多余数据。");
        return writes;
    }
}

internal static partial class BuiltinCheats
{
    private const string ResourcePrefix = "Rewind.Pc.cheats.";

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"^[0-9A-Fa-f]+$")]
    private static partial Regex Hex();

    private static readonly Lazy<IReadOnlyDictionary<string, CheatPack>> Builtin = new(Load);

    public static CheatPack? ForFile(string path)
    {
        var stem = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
        return Builtin.Value.GetValueOrDefault(stem);
    }

    public static CheatWrite[] Resolve(CheatPack pack, IReadOnlyDictionary<string, int>? selected)
    {
        if (selected is null || selected.Count == 0)
            return [];
        var writes = new List<CheatWrite>();
        foreach (var group in pack.Groups)
        {
            if (!selected.TryGetValue(group.Name, out var index) || index <= 0 || index > group.Options.Length)
                continue;
            foreach (var write in group.Options[index - 1].Writes)
            {
                var existing = writes.FindIndex(item => item.Address == write.Address);
                if (existing >= 0)
                    writes[existing] = write;
                else
                    writes.Add(write);
            }
        }
        return [.. writes];
    }

    public static SharedCheatPlan? SharedPlan(CheatPack pack, IReadOnlyDictionary<string, int>? selected)
    {
        var writes = Resolve(pack, selected);
        if (writes.Length == 0)
            return null;
        var labels = new List<string>();
        foreach (var group in pack.Groups)
        {
            if (selected is null || !selected.TryGetValue(group.Name, out var index) || index <= 0 || index > group.Options.Length)
                continue;
            var option = group.Options[index - 1];
            labels.Add(option.Label == "开启" || option.Label.Length == 0 ? group.Name : $"{group.Name}：{option.Label}");
        }
        var summary = string.Join("、", labels);
        if (summary.Length > 160)
        {
            var cut = 159;
            if (char.IsHighSurrogate(summary[cut - 1]))
                cut--;
            summary = summary[..cut] + "…";
        }
        return new SharedCheatPlan(summary.Length == 0 ? $"已启用 {writes.Length} 项效果" : summary, writes);
    }

    public static CheatPack FromRemote(string revision, RemoteCheatPack remote, bool isFc = true)
    {
        var groups = new Dictionary<string, List<CheatOption>>(StringComparer.Ordinal);
        foreach (var entry in remote.Entries)
        {
            if (!groups.TryGetValue(entry.Group, out var options))
                groups[entry.Group] = options = [];
            var label = entry.Title.StartsWith(entry.Group + " · ", StringComparison.Ordinal)
                ? entry.Title[(entry.Group.Length + 3)..]
                : entry.Title == entry.Group || entry.Title.Length == 0 ? "开启" : entry.Title;
            if (options.Any(option => option.Label == label))
                label = $"{label}（{options.Count + 1}）";
            options.Add(new CheatOption(label, [.. entry.Writes.Select(packed => new CheatWrite((ushort)(packed >> 8), (byte)packed, IsFc: isFc))]));
        }
        return new CheatPack($"remote:{revision}", [.. groups.Select(pair => new CheatGroup(pair.Key, [.. pair.Value]))]);
    }

    private static IReadOnlyDictionary<string, CheatPack> Load()
    {
        var result = new Dictionary<string, CheatPack>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in typeof(BuiltinCheats).Assembly.GetManifestResourceNames())
        {
            if (!name.StartsWith(ResourcePrefix, StringComparison.Ordinal) || !name.EndsWith(".cht", StringComparison.OrdinalIgnoreCase))
                continue;
            var stem = name[ResourcePrefix.Length..^4];
            using var stream = typeof(BuiltinCheats).Assembly.GetManifestResourceStream(name);
            using var reader = new StreamReader(stream!, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var pack = Parse(stem, reader.ReadToEnd());
            if (pack.Groups.Length > 0)
                result[stem] = pack;
        }
        return result;
    }

    internal static CheatPack Parse(string stem, string text)
    {
        var groups = new List<CheatGroup>();
        var section = new List<string>();
        var sectionName = "";
        void Flush()
        {
            if (sectionName.Length == 0 || sectionName.Equals("GameInfo", StringComparison.OrdinalIgnoreCase))
                return;
            var group = ParseSection(sectionName, section);
            if (group is { Options.Length: > 0 })
                groups.Add(group);
        }
        foreach (var raw in text.TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                Flush();
                section = [];
                sectionName = line[1..^1].Trim();
                continue;
            }
            if (sectionName.Length > 0 && line.Length > 0)
                section.Add(line);
        }
        Flush();
        return new CheatPack(stem.ToLowerInvariant(), [.. groups]);
    }

    private static CheatGroup? ParseSection(string sectionName, List<string> lines)
    {
        var altName = lines.FirstOrDefault(line => line.StartsWith("Name=", StringComparison.OrdinalIgnoreCase))?[5..].Trim();
        var name = string.IsNullOrWhiteSpace(altName) ? sectionName : altName;
        var options = new List<CheatOption>();
        foreach (var line in lines)
        {
            if (line.StartsWith(';') || line.StartsWith('#') || line.StartsWith("Name=", StringComparison.OrdinalIgnoreCase))
                continue;
            var separator = line.IndexOf('=');
            if (separator <= 0)
                continue;
            var label = line[..separator].Trim();
            var value = line[(separator + 1)..].Trim();
            if (altName is not null && label == "0")
                continue;
            if (altName is not null && value.StartsWith("ON,", StringComparison.OrdinalIgnoreCase))
                value = value[3..];
            if (label.Equals("OFF", StringComparison.OrdinalIgnoreCase) || value.StartsWith("OFF", StringComparison.OrdinalIgnoreCase))
                continue;
            var writes = ParseWrites(value);
            if (writes is null)
                continue;
            var optionLabel = label.Equals("ON", StringComparison.OrdinalIgnoreCase) || Hex().IsMatch(label)
                ? "开启"
                : Spaces().Replace(label, " ");
            if (label.Equals("None", StringComparison.OrdinalIgnoreCase))
                continue;
            var duplicate = options.FindIndex(item => item.Label == optionLabel);
            var option = new CheatOption(optionLabel, writes);
            if (duplicate >= 0)
                options[duplicate] = option;
            else
                options.Add(option);
        }
        return options.Count == 0 ? null : new CheatGroup(name, [.. options]);
    }

    private static CheatWrite[]? ParseWrites(string value)
    {
        var result = new List<CheatWrite>();
        foreach (var part in value.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = part.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 2 || !Hex().IsMatch(fields[0]) || fields[0].Length > 6)
                return null;
            var address = int.Parse(fields[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            if (address is >= 0x100000 and <= 0x10ffff)
                address -= 0x100000;
            if (address is < 0 or > 0xffff)
                return null;
            for (var index = 1; index < fields.Length; index++)
            {
                if (!Hex().IsMatch(fields[index]) || fields[index].Length > 2)
                    return null;
                var byteValue = byte.Parse(fields[index], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                var target = address + index - 1;
                if (target > 0xffff)
                    return null;
                result.Add(new CheatWrite((ushort)target, byteValue));
            }
        }
        return result.Count == 0 ? null : [.. result];
    }
}
