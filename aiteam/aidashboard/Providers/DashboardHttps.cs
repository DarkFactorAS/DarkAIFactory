using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace AiDashboard.Auth;

/// <summary>
/// Serves the dashboard over HTTPS outside Development, because login is refused on plain HTTP
/// (see <see cref="AuthEndpoints"/>) and the session cookies are Secure-only. Kestrel listens with
/// TLS on the container port (8080 by default, <c>Https:Port</c> to change it). The certificate is
/// the one configured in <c>Kestrel:Certificates:Default</c> (Path/Password, or the matching
/// <c>Kestrel__Certificates__Default__*</c> environment variables); without one, a self-signed
/// certificate is generated at startup, so the connection is encrypted but browsers warn once.
/// Plain HTTP is not redirected. When <c>Http:Port</c> is set, Kestrel also opens a plain-HTTP listener on
/// that port (used in staging and production behind the Cloudflare tunnel); it must differ from
/// <c>Https:Port</c>, unless both are 0, in which case the OS assigns distinct ports. Otherwise startup fails.
/// Login over that port requires a trusted
/// <c>X-Forwarded-Proto: https</c> header from a trusted proxy, because
/// <see cref="AuthEndpoints"/> refuses non-HTTPS login and the cookies are Secure-only. Forwarded headers
/// are processed first in the pipeline, and only from loopback plus the addresses or CIDR networks listed in
/// <c>Http:TrustedProxies</c> (array of IPs/CIDRs, e.g. the cloudflared container).
/// Development keeps the normal URLs (plain HTTP behind the Vite dev proxy).
/// </summary>
public static class DashboardHttps
{
    public const int DefaultPort = 8080;
    public const string CertificatePathKey = "Kestrel:Certificates:Default:Path";
    public const string PortKey = "Https:Port";
    public const string HttpPortKey = "Http:Port";
    public const string TrustedProxiesKey = "Http:TrustedProxies";

    public static WebApplicationBuilder UseDashboardHttps(this WebApplicationBuilder builder)
    {
        if (builder.Environment.IsDevelopment())
        {
            return builder;
        }

        var port = builder.Configuration.GetValue(PortKey, DefaultPort);
        var httpPort = builder.Configuration.GetValue<int?>(HttpPortKey);
        // Port 0 asks the OS for a free port, so two zeros still give two different ports.
        if (httpPort == port && port != 0)
        {
            throw new InvalidOperationException(
                $"{HttpPortKey} and {PortKey} must differ, but both are {port}.");
        }

        if (httpPort is not null)
        {
            ConfigureForwardedHeaders(builder);
        }

        var hasConfiguredCertificate = !string.IsNullOrWhiteSpace(builder.Configuration[CertificatePathKey]);
        X509Certificate2? selfSigned = hasConfiguredCertificate ? null : CreateSelfSignedCertificate();

        builder.WebHost.ConfigureKestrel(options =>
        {
            options.ListenAnyIP(port, listen =>
            {
                listen.Protocols = HttpProtocols.Http1AndHttp2;
                if (selfSigned is null)
                {
                    listen.UseHttps();
                }
                else
                {
                    listen.UseHttps(selfSigned);
                }
            });
            if (httpPort is { } plainPort)
            {
                options.ListenAnyIP(plainPort, listen => listen.Protocols = HttpProtocols.Http1AndHttp2);
            }
        });
        return builder;
    }

    private static void ConfigureForwardedHeaders(WebApplicationBuilder builder)
    {
        var trusted = builder.Configuration.GetSection(TrustedProxiesKey).Get<string[]>() ?? [];
        builder.Services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedFor;
            options.ForwardLimit = 1;
            foreach (var entry in trusted.Where(e => !string.IsNullOrWhiteSpace(e)))
            {
                if (IPAddress.TryParse(entry.Trim(), out var address))
                {
                    options.KnownProxies.Add(address);
                }
                else if (System.Net.IPNetwork.TryParse(entry.Trim(), out var network))
                {
                    options.KnownIPNetworks.Add(network);
                }
                else
                {
                    throw new InvalidOperationException($"{TrustedProxiesKey} contains an invalid entry: '{entry}'.");
                }
            }
        });
        builder.Services.AddTransient<IStartupFilter, ForwardedHeadersStartupFilter>();
    }

    /// <summary>Runs forwarded-header processing before everything else Program adds, including authentication.</summary>
    private sealed class ForwardedHeadersStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.UseForwardedHeaders();
            next(app);
        };
    }

    /// <summary>Self-signed server certificate for localhost and this machine, valid for one year.</summary>
    public static X509Certificate2 CreateSelfSignedCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=aidashboard", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddDnsName(Environment.MachineName);
        names.AddIpAddress(IPAddress.Loopback);
        names.AddIpAddress(IPAddress.IPv6Loopback);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            [new Oid("1.3.6.1.5.5.7.3.1")], false)); // Server authentication

        var now = DateTimeOffset.UtcNow;
        using var certificate = request.CreateSelfSigned(now.AddMinutes(-5), now.AddYears(1));
        // Round-trip through PKCS#12 so the private key is usable by SslStream on every platform.
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12), null);
    }
}
