using System.Text.Json;
using System.Text.Json.Nodes;

namespace Couchbox.Apps.Home;

/// <summary>One thing Home Assistant reports: an entity id, its state word and its attributes.</summary>
public sealed record HaState(string EntityId, string State, JsonObject Attributes, string? LastChanged)
{
    public string Domain => EntityId.Contains('.') ? EntityId[..EntityId.IndexOf('.')] : EntityId;

    /// <summary>Home Assistant says the thing is off the network. "unknown" is not this: a scene is "unknown" until it has run once, and it can still be pressed.</summary>
    public bool Unavailable => State == "unavailable";

    public string? Text(string name) => Attributes.TryGetPropertyValue(name, out var n) && n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    public double? Number(string name)
    {
        if (!Attributes.TryGetPropertyValue(name, out var n) || n is not JsonValue v)
        {
            return null;
        }

        return v.TryGetValue<double>(out var d) ? d : v.TryGetValue<int>(out var i) ? i : v.TryGetValue<long>(out var l) ? l : null;
    }

    public IReadOnlyList<string> List(string name) =>
        Attributes.TryGetPropertyValue(name, out var n) && n is JsonArray a ? a.Select(x => x?.ToString() ?? "").Where(x => x.Length > 0).ToList() : [];

    public string FriendlyName => Text("friendly_name") is { Length: > 0 } n ? n : Pretty(EntityId);

    public static string Pretty(string entityId)
    {
        var rest = entityId.Contains('.') ? entityId[(entityId.IndexOf('.') + 1)..] : entityId;
        var words = rest.Replace('_', ' ').Trim();
        return words.Length == 0 ? entityId : char.ToUpperInvariant(words[0]) + words[1..];
    }
}

/// <summary>A room (Home Assistant "area").</summary>
public sealed record HaArea(string Id, string Name);

public sealed record HaDevice(string Id, string? AreaId);

/// <summary>An entry of Home Assistant's entity registry: where the thing lives and whether it should be shown at all.</summary>
public sealed record HaRegistryEntity(string EntityId, string? AreaId, string? DeviceId, string? HiddenBy, string? DisabledBy, string? EntityCategory, string? Name)
{
    /// <summary>Hidden, disabled, or a diagnostic / config entity: none of those belong on a family dashboard.</summary>
    public bool NotForDisplay => HiddenBy is { Length: > 0 } || DisabledBy is { Length: > 0 } || EntityCategory is { Length: > 0 };
}

/// <summary>Rooms, devices and entities as Home Assistant's registries list them. Absent (null) when this sign-in may not read them.</summary>
public sealed record HaRegistry(IReadOnlyList<HaArea> Areas, IReadOnlyList<HaDevice> Devices, IReadOnlyList<HaRegistryEntity> Entities)
{
    public static HaRegistry Parse(JsonElement areas, JsonElement devices, JsonElement entities)
    {
        static string? S(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

        var a = new List<HaArea>();
        if (areas.ValueKind == JsonValueKind.Array)
        {
            foreach (var x in areas.EnumerateArray())
            {
                if (S(x, "area_id") is { Length: > 0 } id)
                {
                    a.Add(new HaArea(id, S(x, "name") is { Length: > 0 } n ? n : id));
                }
            }
        }

        var d = new List<HaDevice>();
        if (devices.ValueKind == JsonValueKind.Array)
        {
            foreach (var x in devices.EnumerateArray())
            {
                if (S(x, "id") is { Length: > 0 } id)
                {
                    d.Add(new HaDevice(id, S(x, "area_id")));
                }
            }
        }

        var e = new List<HaRegistryEntity>();
        if (entities.ValueKind == JsonValueKind.Array)
        {
            foreach (var x in entities.EnumerateArray())
            {
                if (S(x, "entity_id") is { Length: > 0 } id)
                {
                    e.Add(new HaRegistryEntity(id, S(x, "area_id"), S(x, "device_id"), S(x, "hidden_by"), S(x, "disabled_by"), S(x, "entity_category"), S(x, "name") ?? S(x, "original_name")));
                }
            }
        }

        return new HaRegistry(a, d, e);
    }
}

/// <summary>What the connection to Home Assistant is doing, in the words the TV and the web page use.</summary>
public enum HaStatus
{
    NotSetUp,
    Connecting,
    Connected,
    CantReach,
    TokenRejected,
}

/// <summary>An entity changed (or arrived with the first snapshot).</summary>
public sealed record HaStateChange(string EntityId, HaState? Old, HaState? New, bool Initial);

/// <summary>The outcome of one action sent to Home Assistant.</summary>
public sealed record HaCallResult(bool Ok, string? Error = null);
