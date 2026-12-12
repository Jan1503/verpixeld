namespace verpixeld.Orchestrator;

/// <summary>
///     Web server configuration options
/// </summary>
public class WebServerOptions
{
    public const string SectionName = "WebServer";

    /// <summary>
    ///     HTTP port number
    /// </summary>
    public int HttpPort { get; set; } = 5000;

    /// <summary>
    ///     HTTPS port number
    /// </summary>
    public int HttpsPort { get; set; } = 5001;

    /// <summary>
    ///     Enable HTTPS
    /// </summary>
    public bool EnableHttps { get; set; } = true;

    /// <summary>
    ///     Path to SSL certificate file
    /// </summary>
    public string CertificatePath { get; set; } = "server.pfx";

    /// <summary>
    ///     Certificate password
    /// </summary>
    public string CertificatePassword { get; set; } = "ledmatrix";
}
