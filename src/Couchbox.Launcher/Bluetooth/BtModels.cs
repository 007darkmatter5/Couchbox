using System.Text.Json;
using System.Text.Json.Serialization;

namespace Couchbox.Launcher.Bluetooth;

/// <summary>What a device is, in family words. Decided by <see cref="BtClassifier"/>.</summary>
public enum BtKind
{
    Controller,
    Keyboard,
    Mouse,
    Headphones,
    Speaker,
    Remote,
    Other,
}

public enum BtPhase
{
    Idle,
    Looking,
    Pairing,
    Code,
    Done,
    Failed,
}

public enum BtCodeKind
{
    /// <summary>"Type this number on the keyboard, then press Enter."</summary>
    TypeOnKeyboard,

    /// <summary>"Does the device show this number?" Answered with the confirm op.</summary>
    Confirm,
}

public enum BtFailReason
{
    Timeout,
    NotFound,
    Refused,
    Failed,
    NoRadio,
}

/// <summary>The radio, as BlueZ reports it.</summary>
public sealed record BtAdapterInfo(bool Present, bool Powered, bool Discoverable, bool Pairable, bool Discovering)
{
    public bool Ready => Present && Powered;
}

/// <summary>
/// One device as the adapter sees it. <see cref="Id"/> is opaque to everything above the adapter (it is the
/// address, and is the only place an address may live). It is never shown to people.
/// </summary>
public sealed record BtDevice(
    string Id,
    string? Name,
    uint? ClassOfDevice,
    ushort? Appearance,
    string? Icon,
    IReadOnlyList<string> Uuids,
    bool Paired,
    bool Trusted,
    bool Connected,
    int? Battery,
    int? Rssi)
{
    public bool Known => Paired || Trusted;
}

/// <summary>A nearby device the person can choose while adding.</summary>
public sealed record BtFound(string Id, string Name, BtKind Kind);

/// <summary>The pairing session as the launcher polls it. Only the fields of the current phase are set.</summary>
public sealed record BtPairingState(
    BtPhase Phase,
    int? SecondsLeft = null,
    IReadOnlyList<BtFound>? Found = null,
    string? DeviceId = null,
    string? Name = null,
    BtKind? Kind = null,
    BtCodeKind? CodeKind = null,
    string? Code = null,
    bool? AudioReady = null,
    BtFailReason? Reason = null)
{
    public static readonly BtPairingState Idle = new(BtPhase.Idle);
}

/// <summary>One remembered device on the Bluetooth list.</summary>
public sealed record BtListItem(string Id, string Name, BtKind Kind, bool Connected, int? Battery);

public sealed record BtRequest(string? Op, string? Id = null, string? Answer = null);

public sealed record BtResponse(
    bool Ok,
    string? Code = null,
    string? Message = null,
    bool? Present = null,
    bool? Ready = null,
    bool? AudioReady = null,
    IReadOnlyList<BtListItem>? Devices = null,
    BtPairingState? Pairing = null)
{
    public static BtResponse Fail(string code, string message) => new(false, code, message);
}

public static class BtCodes
{
    public const string Invalid = "invalid";
    public const string Failed = "failed";
}

public static class BtJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };
}
