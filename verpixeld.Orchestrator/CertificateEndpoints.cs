namespace verpixeld.Orchestrator;

/// <summary>The HTTPS certificate of the web page: show, replace, make a new one.</summary>
[LogTag("CERT")]
public static class CertificateEndpoints
{
    /// <param name="settings">Keeps the password, so the certificate can be opened after a restart.</param>
    public static void MapCertificateEndpoints(this WebApplication app, CertificateService certService, SettingsFile settings)
    {
        var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(CertificateEndpoints));
        var group = app.MapGroup("/api/settings");

        // Get current certificate info
        group.MapGet("/certificate", () =>
        {
            try
            {
                var info = certService.GetCertificateInfo();

                return Results.Json(new
                {
                    success = true,
                    data = info ?? (object)new { available = false }
                });
            }
            catch (Exception ex)
            {
                return Results.Json(new { success = false, error = ex.Message });
            }
        });

        // Upload a custom certificate (.pfx / .p12)
        group.MapPost("/certificate/upload", async (HttpContext context) =>
        {
            try
            {
                var form = await context.Request.ReadFormAsync();
                var file = form.Files.GetFile("certificate");
                var password = form["password"].ToString();

                if (file == null || file.Length == 0)
                    return Results.Json(new { success = false, error = "No certificate file provided." });

                if (file.Length > 10 * 1024 * 1024) // 10MB max
                    return Results.Json(new { success = false, error = "Certificate file too large (max 10MB)." });

                if (string.IsNullOrEmpty(password))
                    return Results.Json(new { success = false, error = "Certificate password is required." });

                // Read file bytes
                using var ms = new MemoryStream();
                await file.CopyToAsync(ms);
                var pfxBytes = ms.ToArray();

                var (success, message) = certService.UploadCertificate(pfxBytes, password);

                if (success) SavePassword(password);

                return Results.Json(new { success, message });
            }
            catch (Exception ex)
            {
                log.LogError("Upload error: {Message}", ex.Message);
                return Results.Json(new { success = false, error = ex.Message });
            }
        });

        // Regenerate self-signed certificate
        group.MapPost("/certificate/regenerate", () =>
        {
            try
            {
                var (success, message) = certService.RegenerateSelfSigned();

                if (success) SavePassword("rgbdisplay");   // the one self-signed certificates get

                return Results.Json(new { success, message });
            }
            catch (Exception ex)
            {
                log.LogError("Regenerate error: {Message}", ex.Message);
                return Results.Json(new { success = false, error = ex.Message });
            }
        });

        void SavePassword(string password)
        {
            try
            {
                settings.Update(root => SettingsFile.Section(root, "WebServer")["CertificatePassword"] = password);
            }
            catch (Exception ex)
            {
                log.LogWarning("Could not save the password: {Message}", ex.Message);
            }
        }
    }
}
