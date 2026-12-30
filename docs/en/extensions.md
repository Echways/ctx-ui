# Panel extensions

[English](extensions.md) · [Русский](../ru/extensions.md) · [Documentation](README.md)

An extension adds sections, blocks and actions to the ctx-ui panel, changes its navigation and look, and brings its own services, endpoints and database. It is built into a zip archive. An administrator installs the archive with one command and restarts the service; ctx-ui itself is not rebuilt.

## Your first extension in 5 minutes

You need the .NET 10 SDK and a ctx-ui server binary.

```bash
dotnet new install CtxUi.Extensions.Templates
dotnet new ctxui-extension -n Acme.Reports --id acme-reports
cd Acme.Reports

export CTXUI_BINARY=/opt/ctx-ui/ctx-ui
dotnet build -t:CtxUiPreview
```

`CtxUiPreview` publishes the extension into `obj/ctxui-preview/`, starts the panel
with it on `http://127.0.0.1:5199` and prints the panel address, login and
password. Data stays between runs. Stop it with Ctrl+C, change the code, run it again.
Another port: `-p:CtxUiPreviewPort=5200`. The server runs from its own folder, so
keep the files of the server archive next to the binary.

Build the archive when it is ready:

```bash
dotnet publish -c Release
```

The archive `acme-reports-1.0.0.zip` appears next to the `publish` folder. The
version comes from `<Version>` in the project.

## Building blocks

Everything starts in `Register`. It runs once at server start.

```csharp
public sealed class ReportsExtension : IPanelExtension
{
    public void Register(ExtensionContext context)
    {
        context.Panel.AddSection<ReportsPage>(() => Text.Reports);
    }
}
```

`ExtensionContext` gives you `Id`, `Panel`, `Services`, `Configuration` and
`DataDirectory`.

### Sections and captions

A new section stands before the "Access" caption unless you give a position.
Consecutive additions of one extension keep their order.

```csharp
context.Panel
    .AddCaption(() => Text.Billing)
    .AddSection<InvoicesPage>(() => Text.Invoices)
    .AddSection<PaymentsPage>(() => Text.Payments, setup: section => section.Icon(Icons.Payments))
    .AddSection<StatusPage>(() => Text.Status, PanelPosition.After(PanelSections.Overview));
```

Pages are Razor components with `@page`. Every page requires an administrator
sign-in. A page does not need a section: a details page opens by its address.
`PanelSections.Of<TPage>()` names your own section so you can pass it to `Hide`,
`Move` or `Rename`.

### Move, rename, hide

```csharp
context.Panel
    .Move(PanelSections.Journal, PanelPosition.Before(PanelSections.Overview))
    .Rename(PanelSections.Clients, () => Text.Customers)
    .Hide(PanelSections.Metrics);
```

Entries: `Overview`, `Metrics`, `Inbounds`, `Clients`, `Journal`, `AccessCaption`,
`OAuth`, `ApiKeys`. Hiding removes the navigation item, the route stays open
because other sections link to it. A caption with no sections left disappears.
An unknown entry stops the start with an error naming it.

### Slots

A slot is a typed place on a built-in page. The compiler checks that a block
matches the context of its slot.

| Slot | Kind | Context | Where |
| --- | --- | --- | --- |
| `PanelSlots.PageTop(section)` | block | `PanelPage` | under the page head |
| `PanelSlots.PageBottom(section)` | block | `PanelPage` | end of the page |
| `PanelSlots.PageActions(section)` | action | `PanelPage` | buttons in the page head |
| `PanelSlots.ClientActions` | action | `ClientSummary` | client row menu, before "Delete" |
| `PanelSlots.ClientSheet` | block | `ClientSummary` | end of the client form, existing clients only |
| `PanelSlots.InboundActions` | action | `InboundSummary` | inbound row menu, before "Delete" |
| `PanelSlots.InboundSheet` | block | `InboundSummary` | end of the inbound form, existing inbounds only |
| `PanelSlots.ApiKeyActions` | action | `ApiKeySummary` | API key row menu, before "Revoke" |

`section` is one of the `PanelSections` constants except `AccessCaption`. Anything
else stops the start with an error naming it.

### Blocks

```razor
@inherits PanelBlock<ClientSummary>
@inject IPanelData Data

<p>@Context.Name: @Context.UsedCalls</p>
```

```csharp
context.Panel.In(PanelSlots.ClientSheet).AddBlock<UsageBlock>();
```

Blocks are sorted by `order`, then by extension id, then by registration order.
A block that throws shows an error inside its own frame and is logged; the page
keeps working.
Load data when the block is shown, not in `Register`.

### Actions

```csharp
context.Panel
    .In(PanelSlots.ClientActions).AddAction(() => Text.Notify, args =>
        args.Services.GetRequiredService<Notifier>().SendAsync(args.Context.Id))
    .In(PanelSlots.ClientActions).AddSheet<ReportsSheet>(() => Text.Reports, client => client.Name);
```

`AddAction` receives `PanelActionArgs<TContext>`: `Context`, `Dialogs` and
`Services`. When it finishes, the page reloads its data, so a change shows at once.
An exception shows an error message and is logged. To show your own message, throw
`Enfilade.PanelException`, or register your exception type in `Register` with
`context.Services.ShowMessageOf<TException>(failure => failure.Message)`. `AddSheet`
opens a block in a side sheet and passes the row as `Context`; the sheet closes with its
close word, Escape or a click outside. A row context is built only on click, so the menu
costs nothing until it is used, unless the action has a `When` predicate.

`When` scopes the next `AddAction` or `AddSheet` to a synchronous
`Func<TContext, bool>` predicate. The row menu and the page buttons show such an action
only when the predicate returns true for the row. Keep it fast and in memory: it runs on
every render. A predicate that throws hides its action and is logged.

```csharp
context.Panel.In(PanelSlots.InboundActions)
    .When(inbound => known.Contains(inbound.Id))
    .AddAction(() => Text.Open, Open);
```

### Look and styles

```csharp
context.Panel
    .Customize(look =>
    {
        look.Brand = "Acme";
        look.Accent = "#0a7d4f";
        look.Favicon = "_content/Acme.Reports/favicon.svg";
        look.Appearance = Appearance.Light;
    })
    .AddStylesheet("acme.css")
    .AddAccountLink(() => Text.Help, "https://help.example.com");
```

`AddStylesheet` takes a path inside `wwwroot` of the extension. Your stylesheets
load after `panel.css`, so they can override it and the Enfilade design tokens.
`.razor.css` files work as usual and are connected automatically. Only these four
look settings can be changed: the sign-in settings of the panel stay out of reach.
`AddAccountLink` adds a link next to the sign-out link.

### Panel data

`IPanelData` is a singleton: clients, inbounds and daily usage, without secrets.
Tokens, upstream addresses and upstream headers are not part of it.

```csharp
var clients = await data.ClientsAsync();
await data.SetClientEnabledAsync(clients[0].Id, false);
var days = await data.UsageDaysAsync(from, to, clients[0].Id);
```

Since API `2.0` an extension can also create HTTP inbounds and link clients to
them. `SetInboundClientsAsync` replaces the clients of one inbound and leaves
their other inbounds untouched:

```csharp
await data.AddHttpInboundAsync(new HttpInboundDraft("built", "Built", "https://mcp.example.com/mcp"));
await data.SetInboundClientsAsync("built", [clients[0].Id]);
var linked = await data.InboundClientsAsync("built");
await data.RemoveInboundAsync("built");
```

A taken slug, an invalid address or an unknown client throws an exception with the
localized message of the panel. Enfilade shows that message to the user by itself. To
show the reason in your own words, catch the exception and read the message with
`Enfilade.ErrorMessages.Of(exception)`, which returns `null` for any other failure. The
core exception types stay out of reach of extensions. Changes take effect
in the gateway at once.

### Services and settings

Register services in `context.Services`, including `AddHostedService`.
`context.Configuration` is the section `CtxUi:Extensions:<id>`:

```bash
CtxUi__Extensions__acme-reports__Url=https://reports.example.com
```

### Version checks

Register `Enfilade.IVersionUpdates` in `context.Services` to replace the
source queried when an administrator clicks the version under the panel name.

```csharp
context.Services.AddScoped<IVersionUpdates, MyVersionUpdates>();
```

The provider receives the displayed ctx-ui version. Return `null` when there
is no update, or a `VersionUpdate` with the latest version and its release
notes URL. An optional install callback should check the caller’s permission.

### Endpoints

```csharp
public void MapEndpoints(IEndpointRouteBuilder endpoints)
{
    endpoints.MapGet("/status", (Notifier notifier) => notifier.Status);
}
```

They live under `/<panel path>/extensions/<id>/` and require a signed-in
administrator or an API key.

### Start-up work

Implement `IExtensionInitializer` and register it. It runs once at start, before
the server accepts requests. Initializers run one after another in one scope.

```csharp
context.Services.AddScoped<IExtensionInitializer, ImportDefaults>();
```

### Database

```csharp
context.AddDatabase<ReportsDatabase>();
```

This registers the context on SQLite in `<DataDirectory>/data.db` and applies
migrations at every start. Both the scoped context and `IDbContextFactory<TContext>`
are available; Blazor components should take the factory and create a context per
operation, because a component scope lives as long as the browser tab. Add the design package and a factory to create migrations:

```xml
<PackageReference Include="Microsoft.EntityFrameworkCore.Design" Version="10.*" PrivateAssets="all" />
```

```csharp
public sealed class ReportsDatabaseFactory : IDesignTimeDbContextFactory<ReportsDatabase>
{
    public ReportsDatabase CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<ReportsDatabase>().UseSqlite("Data Source=design.db").Options);
}
```

```bash
dotnet ef migrations add Initial
```

Keep other files of the extension in `context.DataDirectory`.

## Rules

- The id matches `^[a-z][a-z0-9-]{0,31}$`, which the build checks, does not repeat a
  path of the server (`login`, `clients`, `api` and so on) and equals the folder name.
- All `@page` routes stand under `/<id>`. An extension that breaks this is not loaded.
- Exactly one class implements `IPanelExtension`, with a public constructor
  without parameters.
- Start a group of sections with your own caption, so the user sees where they come from.
- Out of reach: the sign-in page and built-in page content outside slots.

## Versions and compatibility

The manifest of a package records the extension API version, currently `3.2` (Enfilade 0.4). A
server loads an extension when the major version equals its own and the minor
version is not higher. An incompatible extension is skipped with an error in the
log and the server keeps working.

The server decides the versions of these libraries, and extensions use its copies:
`CtxUi.Extensions`, `Enfilade`, `MudBlazor`, `Jeffijoe.MessageFormat`, ASP.NET Core,
`Microsoft.Extensions.*`, `Microsoft.EntityFrameworkCore*`, `Microsoft.Data.Sqlite`,
`SQLitePCLRaw`, `System.*`. Any other library stays private to the extension and can
differ from the version on the server. Native libraries of an extension are not
officially supported, nor are static files of private Razor libraries.

## Client cabinet (SDK 3.1)

ctx-ui provides sign-in, a session, and a read-only client profile.
Extensions provide cabinet pages and application-specific actions. Pages render
as HTML on the server and require no Blazor client runtime.

To enable the cabinet, set `CtxUi:Cabinet:Enabled=true`,
`CtxUi:Cabinet:Issuer` (the trusted OIDC provider’s exact HTTPS issuer), and
`CtxUi:Cabinet:ClientId`. Supply the secret through
`CtxUi__Cabinet__ClientSecret`. Register the HTTPS callback
`/cabinet/callback` on your public ctx-ui address with the provider.
When deploying behind a reverse proxy, configure trusted proxies in ctx-ui.

Register one implementation of `ICabinetBinding` through `context.Services`.
The binding adapter looks up the current binding for the exact `Issuer` /
`Subject` pair and returns the gateway client UUID or `null` when the binding
is absent or revoked. The server performs the lookup at sign-in and on every
protected request. A binding adapter is required for sign-in.

Implement `IPanelExtension.MapCabinet(CabinetRoutes routes)`.
`MapPage<TPage>`, `MapGet`, and `MapPost` register protected routes beneath
`/cabinet/extensions/{id}`. A page is a static Razor component with a
`[Parameter] public CabinetContext Cabinet { get; set; }` parameter. Omit
`@page` and Blazor interactive render modes. Use browser forms or HTTP
requests to the registered routes for actions from an open page. Handlers
receive the verified identity and profile. Scope client data queries to
`Profile.Id`. The profile reports gateway access, including disabled, expired,
and quota-exhausted states.

- `GET /cabinet/login` starts sign-in. The optional `returnUrl` points
  into the cabinet.
- `GET /cabinet/profile` returns the client profile for the authenticated
  identity, with the name, UUID, access status, limits, and read-only usage
  for the current quota period.
- `GET /cabinet/activity` returns the last 50 logged calls (`requests`), daily totals for the last seven UTC dates with activity (`days`), and active devices (`devices`). All identities bound to a client share its history. Client selection comes from the live binding. Arguments, results, IP addresses and device IDs are omitted.
- `GET /cabinet/antiforgery` issues a token for cabinet POST requests.
  Send `requestToken` in the `headerName` header or `formFieldName` form field.
- `POST /cabinet/logout` ends the local cabinet session. It requires the
  antiforgery token and works after binding revocation. The default response
  is `204` and keeps the current page. Native forms can use
  `POST /cabinet/logout?confirm=true` to replace the page with an HTML
  confirmation (`200`).

## Testing

`CtxUi.Extensions.Testing` starts a real server as a separate process with your
extension installed. Point `CTXUI_BINARY` at a server binary and install the browser
once with `pwsh bin/Debug/net10.0/playwright.ps1 install chromium`.

```csharp
await using var panel = await TestPanel.StartAsync(new TestPanelOptions(extensionsDir, Language: "en"));
using var playwright = await Playwright.CreateAsync();
await using var browser = await playwright.Chromium.LaunchAsync();
var page = await browser.NewPageAsync();

await panel.SignInAsync(page);
await page.GetByRole(AriaRole.Link, new() { Name = "Reports" }).ClickAsync();
Assert.DoesNotContain("fail:", panel.Log);
```

`extensionsDir` holds a folder `<id>` with the published extension, for example from
`dotnet publish -o extensions/acme-reports`. `Settings` pass configuration, `CliAsync`
runs ctx-ui commands against the same data. The panel speaks Russian unless `Language`
says otherwise. Data lives in a temporary folder, the port is free, an administrator is
created for you.

## Examples

- To start a new extension, use the template from
  [Your first extension in 5 minutes](#your-first-extension-in-5-minutes):
  `dotnet new ctxui-extension`.
- The [server builder](builder.md) is a large real example, built only on the
  public contract: [`extensions/builder/CtxUi.Builder`](../../extensions/builder/CtxUi.Builder).
  It shows sections and pages, slots on the inbounds page, a database, hosted
  services, endpoints and the inbound methods of `IPanelData`.

## Install, update, remove

```bash
sudo ctx-ui extension install acme-reports-1.0.0.zip
sudo systemctl restart ctx-ui
ctx-ui extension list
```

The command runs as the service user, so keep the archive where that user can read it, for example in `/tmp`, not in a private home folder.

`install` checks the archive by the same rules as the server: an archive the server
would skip is refused with the reason, and the installed version stays intact.
Installing a new version replaces the old one and keeps its data.
Packages may contain up to 10,000 entries. After decompression, each file
must fit within 128 MiB and the whole package within 512 MiB.

Before replacing or removing a directory, the installer checks that its
manifest identifies the requested extension. If the manifest is damaged,
stop the service, move the directory outside the extension root, and install
a trusted archive. Keep the old directory until you verify the new version.

`list` shows one of `ok`, `disabled`, `incompatible`, `invalid`, and the reason when
the server will not load the extension.

```bash
sudo ctx-ui extension remove acme-reports
sudo ctx-ui extension remove acme-reports --purge
```

The second form also deletes the data of the extension. Restart after every change;
there is no hot reload and no installation from the panel.

In Docker, mount an unpacked extension into `/data/extensions/<id>`, or run
`ctx-ui extension install` inside the container and restart it.

Files live in `<DataDir>/extensions/<id>/`, data in `<DataDir>/extension-data/<id>/`.
`ctx-ui backup` includes both and copies `*.db` files consistently while the server
is writing to them. The folder can be moved with `CtxUi__ExtensionsDir`.

An extension can be turned off without removing it:

```bash
CtxUi__DisabledExtensions=acme-reports,other
```

An exception in `Register`, `MapEndpoints` or an initializer stops the server start.
The message names the extension and this setting.

## Security and reliability

An extension runs with the full rights of the server process. .NET has no sandbox
inside a process. It can read the database and the encryption keys and act on behalf
of every client. Install only what you trust.

An unhandled exception in a `BackgroundService` stops the whole server. Catch
exceptions inside background loops.

Endpoints accept the administrator cookie, so treat any state-changing endpoint as
you would a panel action.

## License

Extensions use the GPL-3.0 packages `CtxUi.Extensions*`, so an extension is licensed
under GPL-3.0. Whoever receives the program also receives its source code. You may
charge for development and you do not have to publish the code.

### Cabinet access extensions

A trusted cabinet binding extension can provide a sign-in page at `/cabinet/access`. See the keyed delegates in `CabinetAccessFlow` under `CtxUi.Cabinet.Access.v1`. The host verifies the configured cabinet OIDC identity or an enabled Connect provider and passes a short-lived first factor to the extension. The extension verifies any additional factors and can independently verify email under `urn:ctx-ui:email`. The host requires a live binding and checks its version on every authenticated request. POST requires a cabinet antiforgery token.

For deployments without a separate cabinet OIDC client, set `CtxUi__Cabinet__Enabled=true` and `CtxUi__Cabinet__ExtensionLogin=true`, omit the three cabinet OIDC fields and install a compatible extension. Connect providers retain their existing callback URLs. A template copies inbound assignments, limits, absolute expiry and access policy. Credentials, usage, metadata and devices stay separate.
