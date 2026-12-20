using System.Text.Json;
using System.Text.Json.Nodes;

namespace Couchbox.Apps.Home;

public enum ProbeKind
{
    Ok,
    CantReach,
    TokenRejected,
}

/// <summary>What a Test found, counted the way the dashboard counts it.</summary>
public sealed record HaCounts(int Lights, int Thermostats, int Cameras, int Scenes, int Locks, int GarageDoors, int Alarms)
{
    public static HaCounts From(IEnumerable<HaState> states)
    {
        var all = states.ToList();
        return new HaCounts(
            all.Count(s => s.Domain == "light"),
            all.Count(s => s.Domain == "climate"),
            all.Count(s => s.Domain == "camera"),
            all.Count(s => s.Domain == "scene"),
            all.Count(s => s.Domain == "lock"),
            all.Count(s => s.Domain == "cover" && s.Text("device_class") == "garage"),
            all.Count(s => s.Domain == "alarm_control_panel"));
    }

    private static string Plural(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";

    /// <summary>"3 lights, 1 thermostat, 2 cameras, 3 scenes, 1 lock, 1 garage door and 1 alarm".</summary>
    public string Sentence()
    {
        var parts = new List<string>
        {
            Plural(Lights, "light", "lights"),
            Plural(Thermostats, "thermostat", "thermostats"),
            Plural(Cameras, "camera", "cameras"),
            Plural(Scenes, "scene", "scenes"),
            Plural(Locks, "lock", "locks"),
            Plural(GarageDoors, "garage door", "garage doors"),
            Plural(Alarms, "alarm", "alarms"),
        };
        return string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1];
    }
}

public sealed record HaProbeResult(ProbeKind Kind, string Message, HaCounts? Counts = null, string? Version = null)
{
    public bool Ok => Kind == ProbeKind.Ok;
}

/// <summary>The Test button: sign in once, count what is there, close. Says in plain words which part failed (can't reach it, or the token was turned down).</summary>
public static class HaProbe
{
    public const string CantReachText = "Couldn't reach Home Assistant at that address. Check the address and the port, that Home Assistant is on, and that this box and Home Assistant are on the same network.";
    public const string TokenRejectedText = "Home Assistant didn't accept that token. Make a new long-lived access token in Home Assistant (your profile, then Security) and paste it here.";

    public static async Task<HaProbeResult> TestAsync(HaConnection connection, IHaTransportFactory factory, TimeSpan? limit = null, CancellationToken ct = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(limit ?? TimeSpan.FromSeconds(12));
        await using var transport = factory.Create();
        try
        {
            await transport.ConnectAsync(connection.WebSocketUri, timeout.Token);
            var hello = Parse(await transport.ReceiveAsync(timeout.Token));
            if (hello is null || Type(hello.Value) != "auth_required")
            {
                return new HaProbeResult(ProbeKind.CantReach, CantReachText);
            }

            var version = hello.Value.TryGetProperty("ha_version", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            await transport.SendAsync(new JsonObject { ["type"] = "auth", ["access_token"] = connection.Token }.ToJsonString(), timeout.Token);
            var answer = Parse(await transport.ReceiveAsync(timeout.Token));
            switch (answer is null ? null : Type(answer.Value))
            {
                case "auth_ok":
                    break;
                case "auth_invalid":
                    return new HaProbeResult(ProbeKind.TokenRejected, TokenRejectedText);
                default:
                    return new HaProbeResult(ProbeKind.CantReach, CantReachText);
            }

            await transport.SendAsync("{\"id\":1,\"type\":\"get_states\"}", timeout.Token);
            for (var i = 0; i < 20; i++)
            {
                var text = await transport.ReceiveAsync(timeout.Token);
                var message = Parse(text);
                if (message is null)
                {
                    if (text is null)
                    {
                        break;
                    }

                    continue;
                }

                if (Type(message.Value) != "result" || !message.Value.TryGetProperty("id", out var id) || id.GetInt32() != 1)
                {
                    continue;
                }

                if (!message.Value.TryGetProperty("success", out var ok) || ok.ValueKind != JsonValueKind.True || !message.Value.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Array)
                {
                    break;
                }

                var states = result.EnumerateArray()
                    .Where(e => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("entity_id", out var eid) && eid.ValueKind == JsonValueKind.String)
                    .Select(e => new HaState(
                        e.GetProperty("entity_id").GetString()!,
                        e.TryGetProperty("state", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() ?? "" : "",
                        e.TryGetProperty("attributes", out var a) && a.ValueKind == JsonValueKind.Object ? JsonNode.Parse(a.GetRawText()) as JsonObject ?? new JsonObject() : new JsonObject(),
                        null))
                    .ToList();
                var counts = HaCounts.From(states);
                return new HaProbeResult(ProbeKind.Ok, "Connected to Home Assistant" + (version is null ? "" : " " + version) + ". Found " + counts.Sentence() + ".", counts, version);
            }

            return new HaProbeResult(ProbeKind.CantReach, CantReachText);
        }
        catch (Exception e) when (e is OperationCanceledException or System.Net.WebSockets.WebSocketException or IOException or HttpRequestException or InvalidOperationException or JsonException or System.Net.Sockets.SocketException)
        {
            return new HaProbeResult(ProbeKind.CantReach, CantReachText);
        }
    }

    private static JsonElement? Parse(string? text)
    {
        if (text is null)
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Type(JsonElement e) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
}
