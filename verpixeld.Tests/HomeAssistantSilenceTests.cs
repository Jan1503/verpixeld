using Microsoft.Extensions.Logging.Abstractions;
using verpixeld.Common;
using verpixeld.Tests.Baseline;

namespace verpixeld.Tests;

/// <summary>A Home Assistant that goes silent without closing the connection must not leave old values on the wall.</summary>
public class HomeAssistantSilenceTests
{
    [Fact]
    public async Task Connects_again_after_home_assistant_went_silent()
    {
        await using var fake = await FakeHomeAssistant.StartAsync();
        fake.States.Add(FakeHomeAssistant.State("sensor.power", "1"));
        var service = new HomeAssistantService(
            new HomeAssistantOptions { Enabled = true, BaseUrl = fake.Url, Token = FakeHomeAssistant.Token }, [],
            NullLogger<HomeAssistantService>.Instance)
        {
            PingEvery = TimeSpan.FromMilliseconds(100),
            SilentLimit = TimeSpan.FromMilliseconds(500),
            LoginLimit = TimeSpan.FromMilliseconds(500)
        };
        service.Start();
        try
        {
            await Until(() => Power(service) == "1", "the first value");

            fake.Silent = true;
            await Until(() => !service.Connected, "the silence is noticed");
            // Long enough that it also tries to log in while nothing answers.
            await Task.Delay(TimeSpan.FromSeconds(3));

            fake.States.Clear();
            fake.States.Add(FakeHomeAssistant.State("sensor.power", "2"));
            fake.Silent = false;
            await Until(() => service.Connected && Power(service) == "2", "the new value");
        }
        finally
        {
            service.Stop();
        }
    }

    private static string? Power(HomeAssistantService service) =>
        service.States.TryGet("sensor.power", out var state) ? state.State : null;

    private static async Task Until(Func<bool> condition, string what)
    {
        for (var i = 0; i < 400 && !condition(); i++) await Task.Delay(50);
        Assert.True(condition(), what);
    }
}
