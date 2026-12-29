using System.Net.WebSockets;

namespace SpotCheck.Brain;

/// <summary>A WebSocket allows one send at a time; this lets replies and background updates share it.</summary>
public sealed class SocketSender(WebSocket ws) : IDisposable
{
    private readonly SemaphoreSlim _turn = new(1, 1);

    public async Task SendAsync(byte[] payload, CancellationToken ct)
    {
        await this._turn.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await ws.SendAsync(payload.AsMemory(), WebSocketMessageType.Binary, endOfMessage: true, ct).ConfigureAwait(false);
        }
        finally
        {
            this._turn.Release();
        }
    }

    public void Dispose() => this._turn.Dispose();
}
