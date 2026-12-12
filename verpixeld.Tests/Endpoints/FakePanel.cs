using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using PixTone;

namespace verpixeld.Tests.Endpoints;

/// <summary>An audio panel with a full screen on a loopback address: answers /status and keeps all it is sent.</summary>
internal sealed class FakePanel : IAsyncDisposable
{
    private readonly WebApplication _web;
    private readonly UdpClient _udp;
    private readonly List<Packet> _got = [];

    private FakePanel(WebApplication web, UdpClient udp)
    {
        _web = web;
        _udp = udp;
        _ = Task.Run(ReceiveAsync);
    }

    public static async Task<FakePanel> StartAsync(string address)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls($"http://{address}:{PixToneProtocol.WebPort}");
        var web = builder.Build();
        web.MapGet("/status", () => Results.Text(
            $$"""{"kind":"verpixeld-audio","host":"Desk","ver":"35-1.0","ip":"{{address}}","screen":2,"up":100}""", "application/json"));
        await web.StartAsync();
        return new FakePanel(web, new UdpClient(new IPEndPoint(IPAddress.Parse(address), PixToneProtocol.Port)));
    }

    public int Count
    {
        get { lock (_got) return _got.Count; }
    }

    public IReadOnlyList<Packet> Since(int at)
    {
        lock (_got) return [.. _got.Skip(at)];
    }

    private async Task ReceiveAsync()
    {
        while (true)
        {
            try
            {
                var r = await _udp.ReceiveAsync();
                lock (_got) _got.Add(new Packet(r.Buffer, r.RemoteEndPoint.Port));
            }
            catch (ObjectDisposedException) { return; }
            catch (SocketException) { if (_udp.Client == null) return; }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _udp.Dispose();
        await _web.DisposeAsync();
    }

    public sealed record Packet(byte[] Data, int Port)
    {
        public string Text => Encoding.UTF8.GetString(Data);
        public bool Is(string magic) => Data.Length >= 4 && Encoding.ASCII.GetString(Data, 0, 4) == magic;
    }
}
