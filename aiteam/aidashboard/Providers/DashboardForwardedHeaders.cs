using Microsoft.AspNetCore.HttpOverrides;

namespace AiDashboard.Auth;

/// <summary>
/// Opt-in processing of <c>X-Forwarded-Proto</c> / <c>X-Forwarded-For</c> from ANY source, enabled with
/// <c>ForwardedHeaders:TrustAll=true</c>. Use case: the dashboard is reached through a Cloudflare tunnel,
/// where cloudflared connects over the plain-HTTP port and sends <c>X-Forwarded-Proto: https</c>; with the
/// header honoured, <see cref="AuthEndpoints"/> sees an HTTPS request and the Secure cookies are issued.
/// The HTTPS-only login check and the Secure-only cookies are not weakened.
/// <para>
/// Security: TrustAll means no proxy or network allow-list is applied, so any client that can reach the
/// plain-HTTP port can claim HTTPS (and spoof its client IP). The recommended mitigation is a host firewall
/// that lets only the cloudflared host reach that port. Without the flag nothing is added here.
/// </para>
/// </summary>
public static class DashboardForwardedHeaders
{
    public const string TrustAllKey = "ForwardedHeaders:TrustAll";

    public static bool IsEnabled(IConfiguration configuration) => configuration.GetValue(TrustAllKey, false);

    public static WebApplicationBuilder AddDashboardForwardedHeaders(this WebApplicationBuilder builder)
    {
        if (!IsEnabled(builder.Configuration))
        {
            return builder;
        }

        builder.Services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.KnownProxies.Clear();
            options.KnownIPNetworks.Clear();
            options.ForwardLimit = 1;
        });
        return builder;
    }

    public static WebApplication UseDashboardForwardedHeaders(this WebApplication app)
    {
        if (IsEnabled(app.Configuration))
        {
            app.UseForwardedHeaders();
        }

        return app;
    }
}
