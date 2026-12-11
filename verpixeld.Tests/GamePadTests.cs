using System.Net;
using System.Net.Sockets;
using PixPlane;
using verpixeld.Services;
using Xunit;

namespace verpixeld.Tests;

public class GamePadTests
{
    private static List<GamePadBindings.Binding> Game(params (string Name, string Shortcut)[] methods) =>
        GamePadBindings.FromMethods(methods.Select(m => (m.Name, (string?)"Controls", (string?)m.Shortcut)));

    [Fact]
    public void Shortcuts_become_bindings_with_press_and_release()
    {
        var b = Game(("Jump", "Space|up"), ("StopLeft", "Left:up|a:up"));
        Assert.Contains(new GamePadBindings.Binding("Space", true, "Jump"), b);
        Assert.Contains(new GamePadBindings.Binding("ArrowUp", true, "Jump"), b);
        Assert.Contains(new GamePadBindings.Binding("ArrowLeft", false, "StopLeft"), b);
        Assert.Contains(new GamePadBindings.Binding("A", false, "StopLeft"), b);
        Assert.Empty(GamePadBindings.FromMethods([("Mute", "General", "M")]));
    }

    [Fact]
    public void A_button_falls_back_to_the_keyboard_key_unless_the_game_binds_it()
    {
        var keys = Game(("Jump", "Space"), ("Left", "Left|A"), ("Pause", "Enter"));
        Assert.Equal(["Jump"], GamePadBindings.Resolve(keys, PadButtons.A, 1, true));
        Assert.Equal(["Left"], GamePadBindings.Resolve(keys, PadButtons.Left, 1, true));
        Assert.Equal(["Pause"], GamePadBindings.Resolve(keys, PadButtons.Start, 1, true));
        Assert.Empty(GamePadBindings.Resolve(keys, PadButtons.A, 1, false));

        var own = Game(("Jump", "Space|PadRT"), ("Fire", "PadA"));
        Assert.Equal(["Fire"], GamePadBindings.Resolve(own, PadButtons.A, 1, true));
        Assert.Equal(["Jump"], GamePadBindings.Resolve(own, PadButtons.RT, 1, true));
    }

    [Fact]
    public void The_second_controller_plays_player_two_only_where_the_game_has_one()
    {
        var single = Game(("Jump", "Space"));
        Assert.Equal(["Jump"], GamePadBindings.Resolve(single, PadButtons.A, 2, true));

        var two = Game(("Jump", "Space|PadA"), ("Jump2", "Pad2A"), ("Left2", "Pad2Left"));
        Assert.Equal(["Jump"], GamePadBindings.Resolve(two, PadButtons.A, 1, true));
        Assert.Equal(["Jump2"], GamePadBindings.Resolve(two, PadButtons.A, 2, true));
        Assert.Equal(["Left2"], GamePadBindings.Resolve(two, PadButtons.Left, 2, true));
        Assert.Empty(GamePadBindings.Resolve(two, PadButtons.Start, 2, true));
    }

    [Fact]
    public void The_streamer_reports_controller_packets_from_the_receiver_in_order()
    {
        using var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var port = ((IPEndPoint)receiver.Client.LocalEndPoint!).Port;
        var got = new List<(int Pad, PadButtons Buttons)>();
        using var streamer = new RgbStreamer("127.0.0.1", port, 8, 8) { PadState = (p, b) => got.Add((p, b)) };
        streamer.SendFrameBgra(new byte[8 * 8 * 4], 8 * 4);
        IPEndPoint? from = null;
        receiver.Receive(ref from);
        byte[] Pad(ushort seq, byte pad, ushort buttons) =>
            [(byte)'V', (byte)'P', (byte)'X', (byte)'D', 5, (byte)(seq >> 8), (byte)seq, pad, (byte)(buttons >> 8), (byte)buttons];
        receiver.Send(Pad(10, 0, 0x0201), from);
        receiver.Send(Pad(9, 0, 0), from);         // overtaken by the one before: dropped
        receiver.Send(Pad(11, 1, 0x2000), from);
        receiver.Send(Pad(12, 0, 0), from);
        Thread.Sleep(50);
        streamer.WaitReady();
        Assert.Equal([(0, PadButtons.A | PadButtons.Start), (1, PadButtons.Right), (0, PadButtons.None)], got);
    }
}
