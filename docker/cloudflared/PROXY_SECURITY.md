# Cloudflare Tunnel ingress

The production Compose stack has no host-published application ports. A locally managed named tunnel routes the public hostname's `/api` and `/api/...` requests to `api:8080`, with all remaining paths routed to `frontend:3000`. Keep both hostname rules before the final 404 rule. Paths are preserved.

The connector has the fixed address `172.30.91.2` on the dedicated `172.30.91.0/29` ingress network. Only this exact proxy address is trusted by the API. Do not attach untrusted containers to this network. The API also joins the database network. Frontend origin is explicitly set from `APP_ORIGIN`, and authentication cookies are always Secure in this deployment. Custom subnets require changing the connector address, both service addresses and the API's trusted proxy setting together.

Set Cloudflare Always Use HTTPS for the public hostname. Cloudflare supplies the visitor scheme and client IP to the connector. The API accepts forwarding information only from its trusted connector and uses the Cloudflare connecting-IP header in this mode. Keep the config's `httpHostHeader` and hostname equal to the host in `APP_ORIGIN`. Use the exact public HTTPS callback URL in the Google OAuth client configuration.

Copy `config.example.yml` to the git-ignored `config.yml`, replace the tunnel UUID and hostname values, and mount the tunnel credentials JSON read-only from outside the repository. The cloudflared image runs as a non-root user, so grant that user read access to those two files. Never mount the account-wide `cert.pem` in the application stack.

The API's own upload limits apply along with Cloudflare's plan-specific upload and connection limits. The previous 31 MiB proxy guard and 180-second timeout no longer apply. Configure cache bypass for API and authenticated pages at Cloudflare. Frontend and API health checks gate connector startup. The connector's built-in `tunnel ready` command checks tunnel connectivity through the container's loopback endpoint at `127.0.0.1:2000/ready`.

References are the Cloudflare configuration and origin parameter documentation at https://developers.cloudflare.com/tunnel/features/locally-managed-tunnels/configuration-file/ and https://developers.cloudflare.com/tunnel/reference/origin-parameters/.
