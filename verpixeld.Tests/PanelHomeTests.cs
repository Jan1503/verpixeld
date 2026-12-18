using System.Buffers.Binary;
using System.Text;
using PixTone;
using verpixeld.Orchestrator;
using Xunit;

namespace verpixeld.Tests;

public class PanelHomeTests
{
    private static string Result(string items) => $$"""{"id":1,"type":"result","success":true,"result":[{{items}}]}""";

    [Fact]
    public void Registry_puts_an_entity_in_its_devices_area_unless_it_has_its_own()
    {
        var reg = HaRegistry.Parse(
            Result("""{"area_id":"flur_og","name":"Flur","floor_id":"og"},{"area_id":"buero","name":"Büro","floor_id":"dg"}"""),
            Result("""{"floor_id":"og","name":"Obergeschoss","level":1},{"floor_id":"dg","name":"Dachgeschoss","level":2}"""),
            Result("""{"id":"dev1","area_id":"flur_og","name":"Smoke","name_by_user":"Rauchmelder Flur"}"""),
            Result("""
                {"entity_id":"binary_sensor.rauch_1","device_id":"dev1","area_id":null},
                {"entity_id":"sensor.batterie_1","device_id":"dev1","entity_category":"diagnostic"},
                {"entity_id":"light.lampe","device_id":null,"area_id":"buero","hidden_by":"user"}
                """));

        Assert.Equal("Flur", reg.AreaOf("binary_sensor.rauch_1")?.Name);
        Assert.True(reg.Entity("sensor.batterie_1")!.Auxiliary);
        Assert.True(reg.Entity("light.lampe")!.Hidden);
        Assert.Equal("Büro", reg.AreaOf("light.lampe")?.Name);
        Assert.Equal(1, reg.Floors["og"].Level);
        Assert.Equal("Rauchmelder Flur", reg.DeviceNames["dev1"]);
        Assert.Equal(2, reg.Siblings("binary_sensor.rauch_1").Count());
    }

    [Fact]
    public void Registry_survives_a_failed_floor_list()
    {
        var reg = HaRegistry.Parse(Result(""), """{"id":2,"type":"result","success":false}""", Result(""), Result(""));
        Assert.Empty(reg.Floors);
    }

    [Theory]
    [InlineData("DG - Büro - Deckenleuchte", "Büro", "Deckenleuchte")]
    [InlineData("Wohnzimmer Stehlampe", "Wohnzimmer", "Stehlampe")]
    [InlineData("Büro", "Büro", "Büro")]
    [InlineData("Deckenleuchte", "Küche", "Deckenleuchte")]
    [InlineData("Haustür", null, "Haustür")]
    [InlineData("KG - Büro - Deckenleuchte - 1", "Büro - Uwe", "Deckenleuchte - 1")]
    [InlineData("AdGuard Home Filterung", "Büro - Uwe", "AdGuard Home Filterung")]
    public void Tile_names_lose_the_room(string name, string? area, string expected) =>
        Assert.Equal(expected, PanelHomeService.ShortName(name, area));

    [Fact]
    public void Alert_packet_has_id_kind_flags_and_text()
    {
        var p = PixToneProtocol.AlertPacket(7, 2, 3, "Smoke · Flur");
        Assert.Equal(PixToneProtocol.MagicAlert, BinaryPrimitives.ReadUInt32LittleEndian(p));
        Assert.Equal("VALR", Encoding.ASCII.GetString(p, 0, 4));
        Assert.Equal(7u, BinaryPrimitives.ReadUInt32LittleEndian(p.AsSpan(4)));
        Assert.Equal(2, p[8]);
        Assert.Equal(3, p[9]);
        Assert.Equal("Smoke · Flur", Encoding.UTF8.GetString(p, 10, p.Length - 10));
        Assert.True(PixToneProtocol.AlertPacket(1, 1, 0, new string('x', 300)).Length <= 106);
    }

    [Fact]
    public void Small_screens_get_smoke_but_no_doorbell()
    {
        var ring = PixToneProtocol.AlertPacket(3, 1, 0, "Front door");
        var smoke = PixToneProtocol.AlertPacket(4, 2, 0, "Smoke · Flur");
        Assert.Same(ring, PanelAlerts.PacketFor(2, ring));
        Assert.Same(smoke, PanelAlerts.PacketFor(2, smoke));
        Assert.Same(smoke, PanelAlerts.PacketFor(1, smoke));
        Assert.Equal(0, PanelAlerts.PacketFor(1, ring)![8]);
        Assert.Null(PanelAlerts.PacketFor(0, smoke));
    }
}

public class MediaNamesTests
{
    [Theory]
    [InlineData("Ein Fall fÃ¼r TKKG (1985)", "Ein Fall für TKKG (1985)")]
    [InlineData("Mama Muh und die KrÃ¤he (2009)", "Mama Muh und die Krähe (2009)")]
    [InlineData("Die drei !! â€“ Toteninsel (2026)", "Die drei !! – Toteninsel (2026)")]
    [InlineData("WALLÂ·E (2008)", "WALL·E (2008)")]
    [InlineData("Ein Fall für TKKG", "Ein Fall für TKKG")]
    [InlineData("Café del Mar", "Café del Mar")]
    [InlineData("Ã la carte", "Ã la carte")]
    [InlineData("東京 Ã¼", "東京 Ã¼")]
    public void Doubly_encoded_names_become_readable(string name, string expected) =>
        Assert.Equal(expected, verpixeld.Configuration.MediaNames.Readable(name));
}
