using Couchbox.Launcher.Bluetooth;
using Tmds.DBus.Protocol;
using Xunit;

namespace Couchbox.Tests;

/// <summary>The BlueZ property dictionaries and error names, parsed without any D-Bus.</summary>
public class BluezWireTests
{
    private const string Adapter = "/org/bluez/hci0";
    private const string Path = "/org/bluez/hci0/dev_AA_BB_CC_00_11_22";

    private static Dictionary<string, VariantValue> Device(Action<Dictionary<string, VariantValue>>? tweak = null)
    {
        var p = new Dictionary<string, VariantValue>
        {
            ["Address"] = VariantValue.String("AA:BB:CC:00:11:22"),
            ["Name"] = VariantValue.String("Xbox Wireless Controller"),
            ["Alias"] = VariantValue.String("Xbox Wireless Controller"),
            ["Class"] = VariantValue.UInt32(0x002508),
            ["Appearance"] = VariantValue.UInt16(0x03C4),
            ["Icon"] = VariantValue.String("input-gaming"),
            ["UUIDs"] = VariantValue.Array(new[] { "00001812-0000-1000-8000-00805F9B34FB", "0000110B-0000-1000-8000-00805f9b34fb" }),
            ["Paired"] = VariantValue.Bool(true),
            ["Trusted"] = VariantValue.Bool(true),
            ["Connected"] = VariantValue.Bool(false),
            ["RSSI"] = VariantValue.Int16(-61),
        };
        tweak?.Invoke(p);
        return p;
    }

    [Fact]
    public void A_full_device_is_read_field_by_field()
    {
        var d = BluezWire.ParseDevice(Path, Device(), new Dictionary<string, VariantValue> { ["Percentage"] = VariantValue.Byte(40) })!;
        Assert.Equal("AA:BB:CC:00:11:22", d.Id);
        Assert.Equal("Xbox Wireless Controller", d.Name);
        Assert.Equal(0x002508u, d.ClassOfDevice);
        Assert.Equal((ushort)0x03C4, d.Appearance);
        Assert.Equal("input-gaming", d.Icon);
        Assert.Equal(["00001812-0000-1000-8000-00805f9b34fb", "0000110b-0000-1000-8000-00805f9b34fb"], d.Uuids);
        Assert.True(d.Paired);
        Assert.True(d.Trusted);
        Assert.False(d.Connected);
        Assert.Equal(40, d.Battery);
        Assert.Equal(-61, d.Rssi);
    }

    [Fact]
    public void A_bare_device_has_nulls_not_zeros()
    {
        var d = BluezWire.ParseDevice(Path, new Dictionary<string, VariantValue>(), null)!;
        Assert.Equal("AA:BB:CC:00:11:22", d.Id);
        Assert.Null(d.Name);
        Assert.Null(d.ClassOfDevice);
        Assert.Null(d.Appearance);
        Assert.Null(d.Icon);
        Assert.Empty(d.Uuids);
        Assert.False(d.Paired);
        Assert.Null(d.Battery);
        Assert.Null(d.Rssi);
    }

    [Fact]
    public void The_alias_wins_over_the_name_and_a_blank_alias_falls_back()
    {
        Assert.Equal("Living room pad", BluezWire.ParseDevice(Path, Device(p => p["Alias"] = VariantValue.String("Living room pad")), null)!.Name);
        Assert.Equal("Xbox Wireless Controller", BluezWire.ParseDevice(Path, Device(p => p["Alias"] = VariantValue.String(" ")), null)!.Name);
    }

    [Fact]
    public void An_unnamed_device_keeps_the_address_like_alias_for_the_core_to_hide()
    {
        var d = BluezWire.ParseDevice(Path, Device(p =>
        {
            p.Remove("Name");
            p["Alias"] = VariantValue.String("AA-BB-CC-00-11-22");
        }), null)!;
        Assert.True(BtAddress.IsAddress(d.Name));
        Assert.Equal("Controller", BtNames.Friendly(d.Name, BtKind.Controller));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(100, 100)]
    [InlineData(101, null)]
    public void Battery_percentage_is_a_byte_and_must_be_sane(int value, int? expected) =>
        Assert.Equal(expected, BluezWire.Battery(new Dictionary<string, VariantValue> { ["Percentage"] = VariantValue.Byte((byte)value) }));

    [Fact]
    public void Battery_is_null_without_the_interface_or_with_the_wrong_type()
    {
        Assert.Null(BluezWire.Battery(null));
        Assert.Null(BluezWire.Battery(new Dictionary<string, VariantValue>()));
        Assert.Null(BluezWire.Battery(new Dictionary<string, VariantValue> { ["Percentage"] = VariantValue.String("40") }));
    }

    [Fact]
    public void Properties_of_an_unexpected_type_are_ignored_rather_than_thrown()
    {
        var d = BluezWire.ParseDevice(Path, Device(p =>
        {
            p["Class"] = VariantValue.String("x");
            p["Paired"] = VariantValue.String("yes");
            p["UUIDs"] = VariantValue.String("nope");
            p["RSSI"] = VariantValue.Int16(0x7FFF);
        }), null)!;
        Assert.Null(d.ClassOfDevice);
        Assert.False(d.Paired);
        Assert.Empty(d.Uuids);
        Assert.Null(d.Rssi);
    }

    [Fact]
    public void Uuid_lists_are_capped_and_lowercased()
    {
        var many = Enumerable.Range(0, 200).Select(i => $"0000{i:X4}-0000-1000-8000-00805F9B34FB").ToArray();
        var uuids = BluezWire.Uuids(new Dictionary<string, VariantValue> { ["UUIDs"] = VariantValue.Array(many) });
        Assert.Equal(BluezWire.MaxUuids, uuids.Count);
        Assert.All(uuids, u => Assert.Equal(u.ToLowerInvariant(), u));
    }

    [Fact]
    public void The_adapter_is_read_from_its_properties_and_absent_is_all_false()
    {
        var info = BluezWire.ParseAdapter(new Dictionary<string, VariantValue>
        {
            ["Powered"] = VariantValue.Bool(true),
            ["Pairable"] = VariantValue.Bool(true),
            ["Discoverable"] = VariantValue.Bool(false),
            ["Discovering"] = VariantValue.Bool(true),
        });
        Assert.True(info.Present);
        Assert.True(info.Ready);
        Assert.True(info.Pairable);
        Assert.False(info.Discoverable);
        Assert.True(info.Discovering);
        Assert.False(BluezWire.ParseAdapter(null).Present);
        Assert.False(BluezWire.ParseAdapter(new Dictionary<string, VariantValue> { ["Powered"] = VariantValue.Bool(false) }).Ready);
    }

    [Fact]
    public void Devices_and_the_adapter_are_found_in_the_object_list_and_other_adapters_devices_are_left_out()
    {
        var objects = new BluezObjects
        {
            ["/org/bluez"] = new() { [BluezWire.AgentManagerIface] = [] },
            ["/org/bluez/hci1"] = new() { [BluezWire.AdapterIface] = [] },
            [Adapter] = new() { [BluezWire.AdapterIface] = [] },
            [Path] = new() { [BluezWire.DeviceIface] = Device(), [BluezWire.BatteryIface] = new() { ["Percentage"] = VariantValue.Byte(77) } },
            ["/org/bluez/hci1/dev_AA_BB_CC_00_11_33"] = new() { [BluezWire.DeviceIface] = Device() },
            [Adapter + "/dev_AA_BB_CC_00_11_22/fd0"] = new() { ["org.bluez.MediaTransport1"] = [] },
        };
        Assert.Equal(Adapter, BluezWire.FindAdapterPath(objects));
        var devices = BluezWire.ParseDevices(objects, Adapter);
        Assert.Single(devices);
        Assert.Equal(77, devices[0].Battery);
        Assert.Null(BluezWire.FindAdapterPath(new BluezObjects()));
    }

    [Theory]
    [InlineData("aa:bb:cc:00:11:22", "AA:BB:CC:00:11:22")]
    [InlineData("AA-BB-CC-00-11-22", "AA:BB:CC:00:11:22")]
    [InlineData(" AA_BB_CC_00_11_22 ", "AA:BB:CC:00:11:22")]
    [InlineData("AA:BB:CC:00:11", null)]
    [InlineData("AA:BB:CC:00:11:22/../x", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Ids_are_canonical_addresses_or_nothing(string? text, string? expected) =>
        Assert.Equal(expected, BluezWire.NormalizeId(text));

    [Theory]
    [InlineData("/org/bluez/hci0/dev_AA_BB_CC_00_11_22", "AA:BB:CC:00:11:22")]
    [InlineData("/org/bluez/hci0/dev_AA_BB_CC_00_11_22/fd0", null)]
    [InlineData("/org/bluez/hci0", null)]
    [InlineData("/org/bluez/hci0/dev_nonsense", null)]
    [InlineData(null, null)]
    public void Object_paths_give_ids(string? path, string? expected) =>
        Assert.Equal(expected, BluezWire.IdFromPath(path));

    [Fact]
    public void Device_paths_are_built_only_from_valid_ids()
    {
        Assert.Equal(Path, BluezWire.DevicePath(Adapter, "aa:bb:cc:00:11:22"));
        Assert.Null(BluezWire.DevicePath(Adapter, "../../etc"));
        Assert.Null(BluezWire.DevicePath(Adapter, null));
    }

    [Theory]
    [InlineData("org.bluez.Error.AuthenticationFailed", BtPairOutcome.Refused)]
    [InlineData("org.bluez.Error.AuthenticationRejected", BtPairOutcome.Refused)]
    [InlineData("org.bluez.Error.AuthenticationCanceled", BtPairOutcome.Refused)]
    [InlineData("org.bluez.Error.AuthenticationTimeout", BtPairOutcome.TimedOut)]
    [InlineData("org.bluez.Error.ConnectionAttemptFailed", BtPairOutcome.Failed)]
    [InlineData("org.bluez.Error.AlreadyExists", BtPairOutcome.Paired)]
    [InlineData("org.bluez.Error.Failed", BtPairOutcome.Failed)]
    [InlineData("org.bluez.Error.InProgress", BtPairOutcome.Failed)]
    [InlineData("org.bluez.Error.NotReady", BtPairOutcome.NoRadio)]
    [InlineData("org.bluez.Error.DoesNotExist", BtPairOutcome.NotFound)]
    [InlineData("org.freedesktop.DBus.Error.ServiceUnknown", BtPairOutcome.NoRadio)]
    [InlineData("org.something.Else", BtPairOutcome.Failed)]
    [InlineData(null, BtPairOutcome.Failed)]
    public void BlueZ_errors_map_to_pair_outcomes(string? error, BtPairOutcome expected) =>
        Assert.Equal(expected, BluezWire.OutcomeFromError(error));
}
