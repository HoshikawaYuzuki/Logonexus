using System.Net;
using Microsoft.AspNetCore.HttpOverrides;

namespace Logonexus.Api.Services;

internal static class ReverseProxyConfiguration
{
    internal static void Configure(ForwardedHeadersOptions options, IConfiguration configuration)
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.ForwardLimit = 1;
        // Cloudflare supplies a single visitor address. Read it only when this
        // deployment opts in; the trusted proxy boundary below still applies.
        if (configuration.GetValue<bool>("ReverseProxy:UseCloudflareConnectingIp"))
            options.ForwardedForHeaderName = "CF-Connecting-IP";
        var proxies = configuration.GetSection("ReverseProxy:KnownProxies").Get<string[]>() ?? [];
        if (proxies.Length > 0)
        {
            options.KnownNetworks.Clear();
            options.KnownProxies.Clear();
            foreach (var value in proxies)
            {
                if (!IPAddress.TryParse(value, out var address))
                    throw new InvalidOperationException("ReverseProxy:KnownProxies must contain IP addresses.");
                options.KnownProxies.Add(address);
                if (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
                    options.KnownProxies.Add(address.MapToIPv6());
            }
        }
        else if (configuration.GetValue<bool>("ReverseProxy:TrustAllProxies"))
        {
            // Explicit compatibility mode for a private container network whose
            // only published ingress sanitizes headers. Never publish the API port.
            options.KnownNetworks.Clear();
            options.KnownProxies.Clear();
        }
        // Otherwise keep the framework's loopback-only trust boundary.
    }
}
