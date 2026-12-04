using System.Text.Json;

namespace Couchbox.Launcher.Install;

/// <summary>One line of <c>lsblk -J</c>, with its children (partitions, and anything stacked on them).</summary>
public sealed record BlockDevice(
    string Name,
    string Kname,
    string Type,
    long Size,
    bool Removable,
    bool? Rotational,
    string? Tran,
    string? Model,
    string? PartType,
    string? FsType,
    string? PartLabel,
    IReadOnlyList<string> MountPoints,
    IReadOnlyList<BlockDevice> Children)
{
    /// <summary>This device and everything below it.</summary>
    public IEnumerable<BlockDevice> Descendants()
    {
        yield return this;
        foreach (var child in Children)
        {
            foreach (var below in child.Descendants())
            {
                yield return below;
            }
        }
    }
}

/// <summary>
/// Reads <c>lsblk -J -b -o NAME,KNAME,PATH,TYPE,SIZE,RM,ROTA,TRAN,MODEL,SERIAL,WWN,PKNAME,PARTTYPE,
/// PARTTYPENAME,FSTYPE,PARTLABEL,LABEL,MOUNTPOINTS</c>. Defensive on purpose: lsblk versions differ in whether
/// numbers and flags are numbers, strings or booleans, and any column can be null.
/// </summary>
public static class LsblkParser
{
    public const string Columns =
        "NAME,KNAME,PATH,TYPE,SIZE,RM,ROTA,TRAN,MODEL,SERIAL,WWN,PKNAME,PARTTYPE,PARTTYPENAME,FSTYPE,PARTLABEL,LABEL,MOUNTPOINTS";

    public static IReadOnlyList<BlockDevice> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !TryGet(document.RootElement, "blockdevices", out var list)
                || list.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var devices = new List<BlockDevice>();
            foreach (var node in list.EnumerateArray())
            {
                if (node.ValueKind == JsonValueKind.Object)
                {
                    devices.Add(ParseNode(node));
                }
            }

            return devices;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static BlockDevice ParseNode(JsonElement node)
    {
        var children = new List<BlockDevice>();
        if (TryGet(node, "children", out var kids) && kids.ValueKind == JsonValueKind.Array)
        {
            foreach (var kid in kids.EnumerateArray())
            {
                if (kid.ValueKind == JsonValueKind.Object)
                {
                    children.Add(ParseNode(kid));
                }
            }
        }

        var mounts = new List<string>();
        if (TryGet(node, "mountpoints", out var points) && points.ValueKind == JsonValueKind.Array)
        {
            foreach (var point in points.EnumerateArray())
            {
                if (point.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(point.GetString()))
                {
                    mounts.Add(point.GetString()!);
                }
            }
        }

        if (TryGet(node, "mountpoint", out var single) && single.ValueKind == JsonValueKind.String
            && !string.IsNullOrEmpty(single.GetString()))
        {
            mounts.Add(single.GetString()!);
        }

        var name = Text(node, "name") ?? string.Empty;
        return new BlockDevice(
            name,
            Text(node, "kname") ?? name,
            Text(node, "type") ?? string.Empty,
            Number(node, "size"),
            Flag(node, "rm") ?? false,
            Flag(node, "rota"),
            Text(node, "tran"),
            Text(node, "model"),
            Text(node, "parttype"),
            Text(node, "fstype"),
            Text(node, "partlabel"),
            mounts,
            children);
    }

    // lsblk writes lower-case keys, but do not depend on it.
    private static bool TryGet(JsonElement node, string name, out JsonElement value)
    {
        foreach (var property in node.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static string? Text(JsonElement node, string name)
    {
        if (!TryGet(node, name, out var value))
        {
            return null;
        }

        var text = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null,
        };
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    private static long Number(JsonElement node, string name)
    {
        if (!TryGet(node, name, out var value))
        {
            return 0;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number))
        {
            return number;
        }

        return value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), out var parsed) ? parsed : 0;
    }

    private static bool? Flag(JsonElement node, string name)
    {
        if (!TryGet(node, name, out var value))
        {
            return null;
        }

        switch (value.ValueKind)
        {
            case JsonValueKind.True:
                return true;
            case JsonValueKind.False:
                return false;
            case JsonValueKind.Number:
                return value.TryGetInt64(out var n) ? n != 0 : null;
            case JsonValueKind.String:
                return value.GetString()?.Trim().ToLowerInvariant() switch
                {
                    "1" or "true" => true,
                    "0" or "false" => false,
                    _ => null,
                };
            default:
                return null;
        }
    }
}
