using System.Net.WebSockets;
using System.Text;

namespace Couchbox.Apps.Home;

/// <summary>One WebSocket to Home Assistant. A seam so the tests can stand in for the server.</summary>
public interface IHaTransport : IAsyncDisposable
{
    Task ConnectAsync(Uri uri, CancellationToken ct);

    Task SendAsync(string text, CancellationToken ct);

    /// <summary>The next whole message, or null when the other side closed.</summary>
    Task<string?> ReceiveAsync(CancellationToken ct);
}

public interface IHaTransportFactory
{
    IHaTransport Create();
}

public sealed class WebSocketTransportFactory : IHaTransportFactory
{
    public IHaTransport Create() => new WebSocketTransport();
}

/// <summary>The real thing: a ClientWebSocket. Messages are joined from their pieces and capped so a broken server cannot fill the memory.</summary>
public sealed class WebSocketTransport : IHaTransport
{
    public const int MaxMessageBytes = 32 * 1024 * 1024;

    private readonly ClientWebSocket _socket = new();

    public async Task ConnectAsync(Uri uri, CancellationToken ct)
    {
        _socket.Options.KeepAliveInterval = TimeSpan.Zero;
        await _socket.ConnectAsync(uri, ct);
    }

    public Task SendAsync(string text, CancellationToken ct) =>
        _socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, ct);

    public async Task<string?> ReceiveAsync(CancellationToken ct)
    {
        var buffer = new byte[16 * 1024];
        using var all = new MemoryStream();
        while (true)
        {
            var part = await _socket.ReceiveAsync(buffer, ct);
            if (part.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            all.Write(buffer, 0, part.Count);
            if (all.Length > MaxMessageBytes)
            {
                throw new InvalidOperationException("message too large");
            }

            if (part.EndOfMessage)
            {
                return Encoding.UTF8.GetString(all.GetBuffer(), 0, (int)all.Length);
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        _socket.Dispose();
        return ValueTask.CompletedTask;
    }
}
