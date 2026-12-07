using System.Text.Json;

namespace Couchbox.Launcher.Bluetooth;

/// <summary>
/// Turns one request line into one response line. Bad input never throws out of here, and nothing logs request
/// contents: only the op name and the kind of exception.
/// </summary>
public sealed class BtDispatcher
{
    public const int MaxRequestChars = 4096;
    public const int MaxIdChars = 64;

    private readonly BluetoothCore _core;
    private readonly Action<string> _log;

    public BtDispatcher(BluetoothCore core, Action<string>? log = null)
    {
        _core = core;
        _log = log ?? (line => Console.Error.WriteLine(line));
    }

    public async Task<string> HandleAsync(string line, CancellationToken ct)
    {
        BtRequest? request = null;
        if (line is { Length: > 0 and <= MaxRequestChars })
        {
            try
            {
                request = JsonSerializer.Deserialize<BtRequest>(line, BtJson.Options);
            }
            catch (JsonException)
            {
            }
        }

        if (request?.Op is null)
        {
            return Serialize(BtResponse.Fail(BtCodes.Invalid, "Bad request."));
        }

        try
        {
            return Serialize(await DispatchAsync(request, ct));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e)
        {
            // Only the kind of error, never its text: it could name a device.
            _log($"couchbox-bt: {OpName(request.Op)} failed: {e.GetType().Name}");
            return Serialize(BtResponse.Fail(BtCodes.Failed, "Something went wrong."));
        }
    }

    private async Task<BtResponse> DispatchAsync(BtRequest request, CancellationToken ct)
    {
        switch (request.Op)
        {
            case "status":
                var status = await _core.StatusAsync(ct);
                return new BtResponse(true, Present: status.Present, Ready: status.Ready, AudioReady: status.AudioReady);
            case "list":
                var list = await _core.ListAsync(ct);
                return new BtResponse(true, Ready: list.AdapterReady, AudioReady: list.AudioReady, Devices: list.Devices);
            case "startPairing":
                return Pairing(await _core.StartPairingAsync(ct));
            case "pairingStatus":
                return Pairing(await _core.PairingStatusAsync(ct));
            case "pair":
                return ValidId(request.Id) ? Pairing(await _core.PairAsync(request.Id!, ct)) : Invalid();
            case "confirm":
                return request.Answer is "yes" or "no" ? Pairing(await _core.ConfirmAsync(request.Answer == "yes", ct)) : Invalid();
            case "cancel":
                return Pairing(await _core.CancelAsync(ct));
            case "forget":
                if (!ValidId(request.Id))
                {
                    return Invalid();
                }

                await _core.ForgetAsync(request.Id!, ct);
                return new BtResponse(true);
            default:
                return BtResponse.Fail(BtCodes.Invalid, "Unknown request.");
        }
    }

    private static BtResponse Pairing(BtPairingState? state) =>
        state is null ? Invalid() : new BtResponse(true, Pairing: state);

    private static BtResponse Invalid() => BtResponse.Fail(BtCodes.Invalid, "Not possible now.");

    private static bool ValidId(string? id) =>
        !string.IsNullOrWhiteSpace(id) && id.Length <= MaxIdChars && !id.Any(char.IsControl);

    /// <summary>Only known op names are ever logged (a bad op could be anything).</summary>
    private static string OpName(string op) =>
        op is "status" or "list" or "startPairing" or "pairingStatus" or "pair" or "confirm" or "cancel" or "forget" ? op : "unknown";

    private static string Serialize(BtResponse value) => JsonSerializer.Serialize(value, BtJson.Options);
}
