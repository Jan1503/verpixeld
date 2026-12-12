using System.Diagnostics;

namespace verpixeld.Orchestrator;

/// <summary>Restart of the machine this program runs on, and the program's own log.</summary>
[LogTag("SYSTEM")]
public static class SystemEndpoints
{
    public static void MapSystemEndpoints(this WebApplication app)
    {
        var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(SystemEndpoints));
        var lifetime = app.Lifetime;

        // Has the lines of all walls as well; a wall's own log is at /wall/{id}/api/logs.
        app.MapLogEndpoints("/api/system/logs");

        // Ends the program in Docker (compose `restart: unless-stopped` brings it back), restarts a Pi.
        app.MapPost("/api/system/reboot", () =>
        {
            try
            {
                if (InstallPaths.RunningInContainer())
                {
                    log.LogInformation("Restart requested — stopping the process");
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(800);
                        lifetime.StopApplication();
                    });
                    return ApiResponse.Ok(new
                    {
                        mode = "container",
                        message = "Container is restarting. Docker will bring the process back if restart is unless-stopped."
                    });
                }

                log.LogInformation("System reboot requested via API");

                _ = Task.Run(async () =>
                {
                    await Task.Delay(1500);

                    // Try multiple methods for Linux reboot
                    // Requires polkit rule: /etc/polkit-1/rules.d/10-allow-reboot.rules
                    var methods = new[]
                    {
                        ("systemctl", "reboot"), // systemd + polkit (preferred)
                        ("/sbin/reboot", ""), // direct call (if root)
                        ("sudo", "/sbin/reboot") // with sudo fallback
                    };

                    foreach (var (cmd, args) in methods)
                        try
                        {
                            Console.WriteLine($"[REBOOT] Trying: {cmd} {args}".Trim());
                            var psi = new ProcessStartInfo
                            {
                                FileName = cmd,
                                Arguments = args ?? "",
                                UseShellExecute = false,
                                RedirectStandardOutput = true,
                                RedirectStandardError = true,
                                CreateNoWindow = true
                            };

                            using var process = Process.Start(psi);
                            if (process != null)
                            {
                                var error = await process.StandardError.ReadToEndAsync();
                                await process.WaitForExitAsync();

                                if (process.ExitCode == 0)
                                {
                                    log.LogInformation("Success with: {Cmd} {Args}", cmd, args);
                                    return; // Reboot initiated
                                }

                                log.LogError("Failed ({ExitCode}): {Error}", process.ExitCode, error);
                            }
                        }
                        catch (Exception ex)
                        {
                            log.LogError("{Cmd} failed: {Message}", cmd, ex.Message);
                        }

                    // Try Windows as last resort
                    try
                    {
                        log.LogInformation("Trying Windows shutdown...");
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = "shutdown",
                            Arguments = "/r /t 0",
                            UseShellExecute = false,
                            CreateNoWindow = true
                        });
                    }
                    catch (Exception winEx)
                    {
                        log.LogError("All methods failed. Last error: {Message}", winEx.Message);
                        log.LogInformation("Configure sudoers: daemon ALL=(ALL) NOPASSWD: /sbin/reboot");
                    }
                });

                return ApiResponse.Ok(new
                {
                    mode = "host",
                    message = "System reboot initiated. The device will restart shortly.",
                    hint = "If reboot fails, run: sudo visudo and add: daemon ALL=(ALL) NOPASSWD: /sbin/reboot"
                });
            }
            catch (Exception ex)
            {
                log.LogError("Request failed: {Message}", ex.Message);
                return ApiResponse.Fail($"Failed to initiate reboot: {ex.Message}");
            }
        });
    }
}
