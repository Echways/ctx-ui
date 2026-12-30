# Configuration

[English](configuration.md) · [Русский](../ru/configuration.md) · [Documentation](README.md)

Deployment settings come from environment variables. The panel also manages public MCP addresses.

| Install method | File | Apply |
| --- | --- | --- |
| binary | `/etc/ctx-ui/ctx-ui.env` | `sudo systemctl restart ctx-ui` |
| Docker | `.env` next to the Compose files | `docker compose up -d` |
| source | `src/CtxUi.Server/appsettings.json` or environment | restart |

## Variables

| Variable | `appsettings.json` key | Default | Meaning |
| --- | --- | --- | --- |
| `Urls` | `Urls` | `http://127.0.0.1:8080` | listen address |
| `CtxUi__PublicUrl` | `CtxUi:PublicUrl` | `http://localhost:8080` | initial public address and fallback OAuth issuer |
| `CtxUi__OAuthIssuer` | `CtxUi:OAuthIssuer` | value of `CtxUi__PublicUrl` | canonical OAuth server origin |
| `CtxUi__DataDir` | `CtxUi:DataDir` | `data` | database and keys directory |
| `CtxUi__Language` | `CtxUi:Language` | `en` | language of gateway errors, CLI, API and the panel until an administrator picks one: `en` or `ru` |
| `CtxUi__RefreshInterval` | `CtxUi:RefreshInterval` | `00:00:01` | how often the server checks for CLI changes |
| `CtxUi__FlushInterval` | `CtxUi:FlushInterval` | `00:00:05` | how often quota counters and the call log are written |
| `CtxUi__UsageRetentionDays` | `CtxUi:UsageRetentionDays` | `30` | call log retention; daily totals are kept forever. The Metrics page offers only periods that fit in it: 90 days needs at least `90` |
| `CtxUi__ConcurrencyWait` | `CtxUi:ConcurrencyWait` | `00:00:01` | how long a request over the concurrency limit waits for a slot before 429 |
| `CtxUi__TrustedProxies` | `CtxUi:TrustedProxies` | empty | addresses and subnets (comma separated) of reverse proxies whose `X-Forwarded-For` and `X-Forwarded-Proto` are trusted; loopback is always trusted |
| `CtxUi__ExtensionsDir` | `CtxUi:ExtensionsDir` | `<DataDir>/extensions` | folder of installed panel extensions, see [extensions](extensions.md) |
| `CtxUi__DisabledExtensions` | `CtxUi:DisabledExtensions` | empty | extension ids (comma-separated) not to load |
| `CtxUi__SessionCheckInterval` | `CtxUi:SessionCheckInterval` | `00:01:00` | how often an open panel rechecks the administrator's session |

Use `Urls`, not `ASPNETCORE_URLS`: the latter is overridden by
`appsettings.json`.

The panel path is stored in the database, not in settings:
`ctx-ui admin path [--new]`.

### Public URLs and harnesses

Open **Public URLs** in the panel to save the global URL and manage harness profiles. The saved global URL takes precedence over `CtxUi__PublicUrl` and survives a restart. The panel applies saves immediately. A profile with a blank override inherits the global URL. Default is always enabled, and the profile identifier is fixed after creation.

For example, save `https://ctx.echwaysfinland.online:9443` as the global URL. Edit **ChatGPT Web**, enable it, enter `https://some-name.trycloudflare.com`, and save. In **Clients**, open **Connection** for a client assigned to `uni` and pick the harness. Default yields `https://ctx.echwaysfinland.online:9443/mcp/uni`. ChatGPT Web yields `https://some-name.trycloudflare.com/mcp/uni`. Every enabled inbound uses the selected profile's origin and its own slug.

Each configured MCP origin must route to this instance. Configure HTTPS at the proxy, forward the original `Host` including any nondefault port, and set `X-Forwarded-Proto: https`. Add the immediate proxy to `CtxUi__TrustedProxies` when it connects from outside loopback. After the first save in **Public URLs**, the MCP gateway and protected-resource discovery accept configured, enabled origins. To keep an old MCP URL after changing the global URL, add its origin as an enabled profile.

The issuer stays at `CtxUi__OAuthIssuer` or the deployment's `CtxUi__PublicUrl` fallback. It must be reachable by OAuth clients. To preserve issuer identity when changing the deployment-level `CtxUi__PublicUrl`, set `CtxUi__OAuthIssuer` to the previous issuer first. See [Configure OAuth for ChatGPT Web](oauth.md#chatgpt-web).

Use `GET /api/v1/harnesses` to list enabled profiles. Add `?harness=chatgpt-web` to the client connection, issue, or reissue API. The CLI accepts `--harness chatgpt-web` with `client show`, `client add`, and `client reissue`.

### Language

`CtxUi__Language` sets the language of gateway error messages, CLI output,
REST API errors and the panel. Each administrator can still switch the panel
language; the choice is kept in a cookie. Logs, the OpenAPI document and the
install scripts are always in English. Any value other than `en` or `ru` stops
the service at start with an error that names the allowed values.

Upgrading from an earlier release: gateway, CLI and API messages used to be in Russian and
are now in English by default. To keep Russian, add the line to
`/etc/ctx-ui/ctx-ui.env` and restart:

```
CtxUi__Language=ru
```

For Docker, add `CTX_UI_LANGUAGE=ru` to `.env` and run `docker compose up -d`.

## OpenTelemetry metrics

Set these variables in the server process environment to export metrics to an OTLP Collector over HTTP:

```dotenv
OTEL_EXPORTER_OTLP_ENDPOINT=http://otel-collector:4318
OTEL_EXPORTER_OTLP_PROTOCOL=http/protobuf
```

The example assumes the server can resolve `otel-collector`. For Docker, pass the variables through to the ctx-ui container. Export is enabled when the endpoint is set. To set the metrics URL directly, use `OTEL_EXPORTER_OTLP_METRICS_ENDPOINT=http://otel-collector:4318/v1/metrics`. This URL takes precedence over the shared endpoint. The default service name is `ctx-ui`.

| Metric | Measurement |
| --- | --- |
| `ctxui.gateway.request.duration` | Request duration in seconds, tagged by HTTP method, status and gateway outcome. Includes forwarded GET and DELETE requests and requests refused at the gateway. |
| `ctxui.gateway.rpc.messages` | JSON-RPC messages, tagged by known MCP method and gateway outcome. Each message in a batch counts individually. |
| `ctxui.gateway.request.body.size` | Bytes in POST bodies read in full. |
| `ctxui.gateway.response.body.size` | Bytes returned by the upstream proxy and the quota response, by HTTP method. |

The exporter also subscribes to the built-in ASP.NET Core, Kestrel, rate limiting and .NET runtime meters. Gateway metric dimensions exclude client IDs, inbound names, upstream addresses, tool names and credentials. Panel reports continue to use the local usage journal.

## Docker

`.env`:

| Variable | Meaning |
| --- | --- |
| `CTX_UI_VERSION` | image tag |
| `CTX_UI_DOMAIN` | required for bundled Caddy, sets the Caddy site and the default public URL |
| `CTX_UI_PUBLIC_URL` | full external URL, including a custom HTTPS port, passed to `CtxUi__PublicUrl`. Required with an external proxy. Defaults to `https://${CTX_UI_DOMAIN}` with bundled Caddy |
| `CTX_UI_OAUTH_ISSUER` | optional canonical OAuth issuer, passed to `CtxUi__OAuthIssuer` |
| `CTX_UI_PORT` | loopback port on the host with an external proxy, defaults to `8080` |
| `CTX_UI_LANGUAGE` | sets `CtxUi__Language`, `en` by default |

Both Compose files set `CtxUi__TrustedProxies` to the private Docker ranges.
See [Docker behind a reverse proxy on the host](install.md#docker-behind-a-reverse-proxy-on-the-host)
for the loopback setup.

The image sets `Urls=http://0.0.0.0:8080` and `CtxUi__DataDir=/data`.

## Data directory

| Path | Contents |
| --- | --- |
| `ctx-ui.db` | SQLite database |
| `keys/` | Data Protection keys |
| `keys/oauth-*.key` | token signing and encryption keys of browser sign-in |

Losing `keys/`: tokens still work but cannot be shown, only reissued;
inbounds with secret headers are disabled until the headers are re-entered;
panel sessions are invalidated. Without `keys/oauth-*.key` every device
signs in again.

If an existing OAuth key cannot be decrypted, startup fails and the files
remain intact. Stop the service and restore the matching Data Protection XML
files and OAuth keys from the same backup. To deliberately rotate the pair,
move both OAuth key files to a private location while the service is stopped,
then restart it. All devices will need to sign in again.
