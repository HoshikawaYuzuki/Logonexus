# Reverse proxy trust

> Legacy configuration. Production deployment now uses cloudflared directly, with a dedicated ingress network and the connector's exact trusted IP. These Nginx files remain to preserve existing local customizations and are not referenced by docker-compose.deploy.yml. See docker/cloudflared/PROXY_SECURITY.md for the active deployment.

The deployment publishes only nginx on loopback. The API port stays private. Nginx replaces incoming X-Forwarded-For with its actual TCP peer address and replaces forwarded scheme and host headers. The API processes one forwarded hop.

Docker Compose explicitly enables ReverseProxy__TrustAllProxies because container addresses are dynamic. Every container that can connect to the API is inside this trust boundary. Keep the API port unpublished and restrict membership of the Docker network. This compatibility mode does not protect against a compromised peer container.

For custom hosting, enabling ReverseProxy__EnableForwardedHeaders now retains the framework's loopback trust defaults. Remote proxies must be listed by their actual IP addresses using ReverseProxy__KnownProxies__0, ReverseProxy__KnownProxies__1 and subsequent indices. Both IPv4 and its IPv6 mapped form are supported. Hostnames and malformed IP addresses are rejected. An explicit IP list takes precedence over TrustAllProxies.

Existing custom deployments that previously relied on trusting every network must configure their trusted proxy IPs before upgrading. TrustAllProxies is an explicit compatibility option only for isolated ingress networks.

For public HTTPS hosting, retain Security__RequireSecureCookies=true and configure the TLS gateway and nginx together. The supplied nginx listener is HTTP and derives the forwarded scheme from its own connection. A gateway terminating TLS before nginx therefore needs an appropriate trusted scheme configuration or nginx TLS termination for OAuth callback URLs. Do not copy arbitrary client X-Forwarded-Proto headers. If preserving the original client IP through another gateway, configure nginx real_ip with that gateway's exact trusted addresses. The default configuration treats that gateway as the client, matching the existing API's single-hop behavior.

The local HTTP Compose workflow and its cookie defaults remain available. Verify HTTPS OAuth callback URLs when adapting it to a public gateway.
