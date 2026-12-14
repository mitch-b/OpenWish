# Copilot Instructions

OpenWish is a .NET 11, self-hosted wishlist and gift-exchange application. It
uses ASP.NET Core Blazor with server rendering and interactive Server components,
EF Core with PostgreSQL, and .NET Aspire for local orchestration.

## Commands

Run commands from `src/`, which contains `OpenWish.slnx`:

```bash
dotnet build
dotnet format
dotnet test
dotnet run --project OpenWish.AppHost
```

The AppHost starts PostgreSQL, pgAdmin, and `OpenWish.Web`; set its local
PostgreSQL credentials first:

```bash
cd src/OpenWish.AppHost
dotnet user-secrets set Parameters:sqlUser "openwish"
dotnet user-secrets set Parameters:sqlPassword "D0 not use this in prod!"
```

Run one test with:

```bash
dotnet test OpenWish.Shared.Tests/OpenWish.Shared.Tests.csproj \
  --filter "FullyQualifiedName~Namespace.Type.Method"
```

Run the committed browser/API verification from the repository root with
`scripts/verify-e2e.sh`. It uses an isolated Docker Compose stack, synthetic
data, and a Development-only login endpoint; never enable that endpoint in
production.

Before pushing final changes, run `scripts/verify-dotnet.sh` and
`scripts/verify-e2e.sh` from the repository root. The first is the exact CI
.NET gate: restore, format verification, build, and **all** solution tests,
including `OpenWish.Web.Tests`. Targeted tests are useful during development,
but do not replace this final gate. `dotnet format` does not repair every
analyzer violation automatically; resolve reported naming violations too.
TRX results, including captured server output, are written to
`src/TestResults/`.

For every UI-impacting PR, stage review-only screenshots in ignored
`pr-assets/`, upload them as GitHub user attachments, and embed desktop and
mobile images in the PR template's screenshot fields. Declare `UI impact: yes`
even when visible behavior changes only through backend code. Inspect the
affected journey on the latest revision; include before/after views for polish.
The `screenshots` CI check requires images for UI source changes and rejects
committed `pr-assets/` files. See `.docs/SCREENSHOTS.md`. Browser verification
now writes evidence and walkthrough captures under `pr-assets/` by default;
refresh committed documentation screenshots only intentionally.

After updating a branch from `main` or resolving conflicts, rerun both gates
on the resulting tree. When authorized to merge, wait for the required
`dotnet` and `browser` checks on the latest PR revision; do not bypass
protection, weaken tests, or treat a green Docker build as approval to merge.
Investigate failed checks and read their artifacts before retrying. Report
an unresolved failure rather than repeatedly rerunning it until it is green.

`OpenWish.Web.Tests` hosts the real web app with `WebApplicationFactory` and a
disposable PostgreSQL container (Testcontainers), so Docker must be running
for `dotnet test`; set `OPENWISH_TEST_POSTGRES` to reuse an existing server.

Use `scripts/agent-environment.sh deploy` when a persistent local review
instance is useful. It verifies changes before promoting them to a separate
Compose project on port 9090 by default. Never point it at the Aspire
database, ports, network, or volume.

For EF Core model changes, create migrations from the repository root:

```bash
dotnet ef migrations add <MigrationName> -p src/OpenWish.Data -s src/OpenWish.Web
```

`OpenWish.Web` applies pending migrations at startup only when
`OpenWishSettings:OwnDatabaseUpgrades` is `true`; the Aspire host enables it
for local development.

## Architecture

`OpenWish.AppHost` is the local development entry point. It provisions the
PostgreSQL resource and passes its `OpenWish` connection string to
`OpenWish.Web`.

`OpenWish.Web` is the production host. It owns ASP.NET Core Identity,
authentication, Razor component rendering, TLS/proxy setup, startup migration
execution, and the controllers for external contracts: the connected-app API
and OAuth, guest event forms, language selection, and wishlist portability. It
registers the application services and maps the `OpenWish.Web.UI` components.

`OpenWish.Web.UI` is a Razor class library holding the interactive UI. Its
components use `@rendermode InteractiveServer`, the only registered
interactive render mode, and inject the `OpenWish.Shared` service interfaces,
which resolve to the `OpenWish.Application` implementations in-process. It
references only `OpenWish.Shared`.

`OpenWish.Shared` is the UI/application boundary: DTOs, request models, and
service interfaces live here. `OpenWish.Application` contains the server-side
implementations, business rules, entity converters, external product lookup,
email, and activity logic. `OpenWish.Data` owns `ApplicationDbContext`, EF
entities, attributes, and migrations. `OpenWish.ServiceDefaults` adds Aspire
service discovery, resilience, health, logging, and OpenTelemetry defaults.

## Cross-project conventions

- Add a feature as a vertical slice: shared models and an interface in
  `OpenWish.Shared`, the implementation and registration in
  `OpenWish.Application`, and components in `OpenWish.Web.UI` that inject the
  interface. Add a controller only for callers outside the Blazor UI, such as
  form posts, file downloads, or the connected-app API.
- Application services are the authorization boundary. Every method that reads
  or changes user data takes the caller's user ID (components get it from
  `IUserContextService`) and enforces access itself; components may hide
  controls, but never rely on that for security.
- Server application services use `IDbContextFactory<ApplicationDbContext>`;
  create and asynchronously dispose a context within each operation with
  `await using var context = await _contextFactory.CreateDbContextAsync()`.
  Do not inject a long-lived `ApplicationDbContext` into these services.
- Public routes use entity `PublicId` values rather than internal integer
  keys. Preserve authorization and viewer-specific filtering in application
  services. Controllers obtain the authenticated caller through
  `ApiUserContextService`; do not trust a caller-supplied user ID for access
  decisions.
- Most domain records use soft deletion (`Deleted`) and timestamps inherited
  from `BaseEntity`. Queries for active records consistently filter
  `!entity.Deleted`; deletion operations set the flag rather than removing
  rows.
- Register services through each project's `AddOpenWish*Services` extension
  method, rather than adding unrelated registrations directly to `Program.cs`.
  Server-side authentication state and user context have different Razor and
  controller implementations; retain that separation.
- The operator console (`/admin`) is for server administrators only: the
  Identity role `Administrator` or a confirmed email in
  `OpenWishSettings:Administrators`. Pages use
  `[Authorize(Policy = OpenWishAuthorization.AdministratorPolicy)]`, which
  checks the database on every request, and every `IAdministrationService`
  method rechecks the caller. Add administrator settings as a new
  `AdminSection` in `OpenWish.Web.UI/Components/Admin/AdminSections.cs`.
  Instance-wide settings live in the single-row `InstanceSettings` table;
  missing or unknown values must fall back to the previous behavior.
- Registration mode (open, invite-only, closed) is enforced through
  `IRegistrationPolicyService` in both `Register.razor` and
  `ExternalLogin.razor`. Keep sign-in for existing accounts and guest event
  access working in every mode.
- Connected apps (`OpenWish.Application/Integrations`, documented in
  `.docs/INTEGRATIONS.md`) authenticate with their own bearer scheme that only
  `IntegrationApiController` accepts. Keep app tokens off browser endpoints,
  scope every query to the connection's allowed lists and the ideas it added,
  and never return reservations, purchases, or comments to an app.
- Central package versions are in `src/Directory.Packages.props`. All
  projects target `net11.0` with nullable reference types and C# 15
  enabled by `src/Directory.Build.props`.
- Follow `src/.editorconfig`: file-scoped namespaces, primary constructors
  where suitable, `var` for obvious types, `I`-prefixed interfaces, and
  underscore-prefixed private fields. EF migrations are generated code.
- Read `PRODUCT_DIRECTION.md` and `PLAN.md` before autonomous product work.
  Routine automation alternates polish days (fix jank in one core journey,
  even without reported bugs) and feature days (owner `autowork` issues, then
  roadmap items, with a major feature on a regular cadence). Invisible
  code-health work is not a daily increment on its own. Each increment
  includes tests, browser evidence, screenshots, and a dated release note.

## Configuration and secrets

Keep credentials out of source control. Local secrets belong in .NET user
secrets; production configuration uses environment variables (for example,
`ConnectionStrings__OpenWish` and
`OpenWishSettings__EmailConfig__SmtpPass`). Optional Google authentication,
SMTP email, OpenAI integration, TLS, and forwarded-proxy settings are
configured through `OpenWish.Web` configuration.