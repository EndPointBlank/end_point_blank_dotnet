# EndPointBlank (.NET)

.NET SDK for [EndPointBlank](https://endpointblank.com) (ASP.NET Core, or any .NET 8 application).
Use it to authorize service-to-service API calls, report endpoint versions, and see which clients
still call deprecated API versions. It covers endpoint tracking, request authorization,
error/request/response/log reporting, client-side data masking, and the organization management
API.

There are two packages:

| Package | What it holds |
|---|---|
| `EndPointBlank` | The runtime: configuration, access tokens and the `HttpClient` token handler, authorization, reporting, masking, endpoint registration and the management API client. Depends only on the BCL and `Microsoft.Extensions.Logging.Abstractions`. |
| `EndPointBlank.AspNetCore` | ASP.NET Core integration: `AddEndPointBlank()`/`UseEndPointBlank()`, authorization filters and attributes, endpoint registration from the route table, the `IHttpClientBuilder` extension and an `ILoggerProvider`. |

## Installation

Both packages are on nuget.org:
[EndPointBlank](https://www.nuget.org/packages/EndPointBlank) and
[EndPointBlank.AspNetCore](https://www.nuget.org/packages/EndPointBlank.AspNetCore).

```sh
dotnet add package EndPointBlank.AspNetCore   # ASP.NET Core apps (brings in EndPointBlank)
dotnet add package EndPointBlank              # anything else
```

Requires **.NET 8** or later.

## Quick start

```csharp
using EndPointBlank.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddEndPointBlank(o =>
{
    o.ClientId = "your-client-id";
    o.ClientSecret = "your-client-secret";
    o.AppName = "my-app";
    o.Environment = "production";
});

var app = builder.Build();
app.UseEndPointBlank();   // report requests/responses/errors automatically

app.MapGet("/students/{id:int}", (int id) => new { id })
   .RequireEndPointBlankAuthorization();

app.Run();
```

That's it. Every request and response that passes through the middleware is now reported to
EndPointBlank. Unhandled exceptions are captured and sent as error reports. The application's
route endpoints are registered with EndPointBlank once it has started.

## Configuration

`EndPointBlankOptions` holds every runtime setting. In ASP.NET Core, set it in
`services.AddEndPointBlank(o => ...)`. Elsewhere, create an `EndPointBlankRuntime` with it, or
change the process-wide default through `EndPointBlankSdk.Configure(o => ...)`.

Some settings also fall back to `ENDPOINTBLANK_*` environment variables, so the library works
with zero code changes in 12-factor deployments (e.g. container environments where secrets are
injected as env vars). **Precedence for those settings is:**

```
value set on EndPointBlankOptions  >  ENDPOINTBLANK_* environment variable  >  built-in default
```

Precedence is resolved at *read* time, not at startup. An env var set after the process starts
still takes effect, as long as no explicit value was set for that setting.

| `EndPointBlankOptions` property | Env var fallback | Default | Notes |
|---|---|---|---|
| `ClientId` | `ENDPOINTBLANK_CLIENT_ID` | `null` | Your EndPointBlank client ID. |
| `ClientSecret` | `ENDPOINTBLANK_CLIENT_SECRET` | `null` | Your EndPointBlank client secret. |
| `BaseUrl` | `ENDPOINTBLANK_BASE_URL` | `https://in.endpointblank.com` | Control-plane API (authorize/authenticate, access tokens, endpoint updates). |
| `LogBaseUrl` | `ENDPOINTBLANK_LOG_BASE_URL` | `https://log.endpointblank.com` | Log-plane API (requests/responses/logs/application errors). |
| `AppName` | `ENDPOINTBLANK_APP_NAME` | `null` | Application name reported to the API. |
| `Environment` | `ENDPOINTBLANK_ENV` | `null` | Runtime environment name (e.g. `"production"`). |
| `WorkerCount` | — | `4` | Background workers per report stream when `LogMode = LogMode.Delayed`. Less than 1 throws. |
| `LogMode` | — | `LogMode.Direct` | `Direct` sends each report as it is written; `Delayed` queues it for background workers. |
| `ShutdownTimeout` | — | 5 seconds | How long shutdown (the host's flush plus `DisposeAsync`, together) keeps sending queued reports before it cancels and drops the rest. `Timeout.InfiniteTimeSpan` or a value over about 24.8 days (`TimeSpan.MaxValue`) waits until everything is sent; any other negative value throws. |
| `VersionFinder` | — | `null` | Optional `Func<InboundRequest, string?>` for custom API-version detection, overriding the built-in header/query/path lookup. |
| `ApplicationVersion` | — | `null` | Overrides the app version sent with endpoint registration (`app_version`). |
| `TokenTtl` | — | `null` | Optional access-token TTL in seconds, sent to the token endpoint. Less than 1 throws. |
| `CacheTtl` | — | `300` | Seconds a successful authorization result is cached. `0` disables the cache. A negative value throws; see [`CacheTtl`](#cachettl). |
| `TrustProxyHeaders` | — | `true` | Whether the per-request `scheme`/`host`/`port` report honors `X-Forwarded-Proto`/`-Host`/`-Port`. See [Reported base URL](#reported-base-url). |
| `MaskingRules` | — | empty | Ordered `MaskingRule` list. See [Data masking](#data-masking). |
| `MaskHook` | — | `null` | Optional `Func<JsonObject, string, JsonObject>` `(payload, recordType) => payload`, run after rule-based masking. A request body it returns as a string or as parsed JSON is still pruned to `ReportedBodyLimit`. |
| `DeriveBaseUrlFromClientId` | — | `false` | Derive the intake hostname from a slug-prefixed `ClientId` when no base URL is set. See [Intake hostname from `ClientId`](#intake-hostname-from-clientid). |

A `BaseUrl` or `LogBaseUrl` must be the bare origin. Assigning one that ends in `/api` throws
`ArgumentException`. Reading one that resolves to such a value (from the environment) throws
`ConfigurationException`. A trailing slash is dropped.

`EndPointBlankRuntime.Configure(o => ...)` changes settings atomically. The change runs against a
copy, and the copy replaces the current settings only if every setter succeeded. A setter that
throws leaves everything as it was.

### `CacheTtl`

| `CacheTtl` | Meaning |
|---|---|
| not set | the default, 300 seconds |
| `0` | the authorization cache is disabled |
| a positive number | that many seconds |
| a negative number | `ArgumentOutOfRangeException`. Use `0` to disable the cache |

`CacheTtl` is an `int`, so the Python SDK's `None` and non-integer cases cannot arise here. The
cache is in-process and holds at most 1000 entries. Each entry is checked against the
*currently* configured `CacheTtl` on every read. Lowering it at runtime therefore shortens
entries already cached, and raising it never extends an entry past the expiry it was written
with. A read or write made while the cache is disabled clears the **entire** cache.

### Reported base URL

Every request payload carries the base URL the *caller* used, as three separate fields:
`scheme`, `host` and `port`. A field that cannot be resolved is left out rather than sent as
null. EndPointBlank uses these to fill in an application environment's base URL for you,
instead of asking someone to type it.

By default the library honors `X-Forwarded-Proto`, `X-Forwarded-Host` and `X-Forwarded-Port`,
reading the **last** comma-separated hop. It resolves them the same way the Python, Ruby, JS,
Java and Elixir clients do, so all of them answer identically for the same request. It reads
the headers itself and does not depend on ASP.NET Core's `ForwardedHeadersMiddleware`.

**Turn this off if your application is reachable directly, with no proxy in front of it.** Turn
it off too if you would rather report nothing than something a caller could influence:

```csharp
builder.Services.AddEndPointBlank(o => o.TrustProxyHeaders = false);
```

With it off, the `X-Forwarded-*` headers are ignored entirely, and `scheme`, `host` and `port`
come from the connection and the `Host` header only.

### Intake hostname from `ClientId`

Each organization's intake will answer at its own hostname,
`https://<slug>.in.endpointblank.com`, and every new client ID starts with that slug and a dot.
With `DeriveBaseUrlFromClientId = true`, the library picks its intake in this order:

1. `BaseUrl`, or else `ENDPOINTBLANK_BASE_URL`, if either is set;
2. else, if the client ID carries a slug prefix, `https://<slug>.in.endpointblank.com`;
3. else `https://in.endpointblank.com`.

A client ID carries a slug prefix only when two things hold. The part before its first `.` must
have the exact shape of an organization slug (`EndPointBlankOptions.ClientIdSlug`). Something
must also follow the dot. A credential issued before slugs keeps calling
`https://in.endpointblank.com`, including one with a `.` in it such as `my.client`.

**This is off by default.** It will turn on by default in a later release, once DNS and TLS for
`*.in.endpointblank.com` are live. The logs hostname is never derived.

Every call to intake also sends `x-epb-sdk: dotnet/<version>`. This lets EndPointBlank tell
which SDK versions use a credential before it moves an organization to another intake.

### 12-factor / env-var example

```sh
export ENDPOINTBLANK_CLIENT_ID="your-client-id"
export ENDPOINTBLANK_CLIENT_SECRET="your-client-secret"
export ENDPOINTBLANK_APP_NAME="my-app"
export ENDPOINTBLANK_ENV="production"
```

```csharp
builder.Services.AddEndPointBlank();   // picks up all ENDPOINTBLANK_* env vars above
```

## Usage

### Authorization

To call a provider (another application), you need an EndPointBlank access token minted for it.
The simplest way is to add the token handler to the `HttpClient` you use for that provider:

```csharp
builder.Services.AddHttpClient<OrdersClient>(c => c.BaseAddress = new Uri("https://api.example.com/"))
    .AddEndPointBlankTokens();
```

Outside ASP.NET Core, wrap a handler yourself: `new EndPointBlankTokenHandler(runtime) { InnerHandler = new HttpClientHandler() }`.
You can also build the header directly:

```csharp
try
{
    // Pass the URL you are about to call, NOT a hostname.
    var header = await runtime.Authorization.HeaderAsync("https://api.example.com/orders"); // "Bearer <token>"
}
catch (TokenUnavailableException e)
{
    // No token could be minted. Do not make the call, and do not send Basic credentials instead.
    logger.LogWarning("{Message} (outcome={Outcome})", e.Message, e.Outcome);
    throw;
}
```

**Your client ID and secret are never sent to a provider.** No token can be minted when
EndPointBlank:

- is unreachable or times out;
- rejects the credential (401);
- resolves the URL to no registered environment (4xx);
- fails (5xx).

In any of these cases, `HeaderAsync` (and the handler) throws `TokenUnavailableException`
instead of falling back to HTTP Basic. The message says why, in fixed words, and never quotes
intake's response body.

The exception carries what you need to decide whether a retry can help:

- `BaseUrl` is the URL you asked about, stripped to scheme, host, port and path.
- `Failure` is the outcome and status of the failed mint.
- `Outcome` is the `TokenOutcome`. A retry can help after `TransportError` or `ServerError`, and
  cannot after `CredentialRejected` or `RequestRejected`.
- `Status` is the HTTP status, or `null` when nothing answered.
- `Unexpected` is true when the mint threw instead, with the exception as `InnerException`.

A missing client ID or secret throws `ConfigurationException` instead: nothing is sent, and
retrying cannot help. An empty or non-http(s) URL throws `ArgumentException` without a request.

Userinfo, query and fragment are removed from the URL before the token request. They are never
sent to intake, logged, or kept on the exception. Tokens are cached per application environment,
keyed on the canonical base URL intake resolves the request to, and matched by longest prefix.
They are refreshed when less than two minutes remain. The token handler discards a token when
the provider answers 401, so the next request mints a fresh one.

The SDK's own calls to EndPointBlank (authorize, token minting, endpoint registration, the
writers) still authenticate with HTTP Basic from the client ID and secret.

### Protecting endpoints

Route authorization is enforced with these, in order of preference:

- `RequireEndPointBlankAuthorization()` / `RequireEndPointBlankAuthentication()` on a minimal API
  endpoint or group. They add an endpoint filter, which also works without the middleware. Without
  `UseEndPointBlank()` the check still runs, but the caller is not recorded on the request and no
  `Deprecation`/`Sunset` headers are added: those two need the middleware.
- `[EndPointBlankAuthorized]` / `[EndPointBlankAuthenticated]` on an MVC controller or action.
  These are authorization filters. On a minimal API endpoint they are metadata: whenever routing
  selects such an endpoint, it is replaced with one that runs the check before the handler, so
  the check does not depend on where `UseEndPointBlank()` sits. A re-execution by
  `UseExceptionHandler("/path")` or `UseStatusCodePagesWithReExecute` placed after
  `UseEndPointBlank()`, which never passes through the middleware, is still checked. The
  application also refuses to start when `UseEndPointBlank()` is missing, comes before an
  explicit `UseRouting()`, or is added only inside a `Map()`/`UseWhen()`/`MapWhen()` branch.

CORS preflight requests (`OPTIONS` with `Origin` and `Access-Control-Request-Method`) to an
endpoint with CORS metadata are not checked up front, because they carry no credentials and
`UseCors()` answers them. So `UseEndPointBlank()` may come before or after `UseCors()`. If no
CORS policy answers the preflight (a misspelt `RequireCors` name, `[EnableCors]` with no default
policy, no `UseCors()`), ASP.NET Core would pass it on to the endpoint. The middleware therefore
runs the check before the endpoint's handler in that case, and the preflight is refused like any
other unauthenticated request: a protected handler never runs unchecked.

```csharp
app.MapGet("/students/{id:int}", (int id) => ...).RequireEndPointBlankAuthorization();
app.MapGet("/me", () => ...).RequireEndPointBlankAuthentication();

[ApiController]
[EndPointBlankAuthorized]
public class StudentsController : ControllerBase { ... }
```

A refused request is answered with intake's own verdict as the status code, and
`{"error": "Authorization failed: <reason>"}` as the body:

| intake answered | status |
| --- | --- |
| 401 | `401`: re-check or re-issue the credential |
| 403 | `403`: ask for a grant covering this endpoint |
| any other non-201 | that status, verbatim |
| nothing at all | `503`: the check could not be made |

Code that calls the check itself gets an `UnauthorizedException` with that `StatusCode`. One
way is `EndPointBlankGate.CheckAsync(httpContext, EndPointBlankCheck.Authorize)`. The other is
`UnauthorizedException.From(response, "Authorization")` after
`runtime.Authorizer.AuthorizeAsync(...)`. An `UnauthorizedException` thrown from your own
endpoint is rendered the same way, and is never reported as an error.

Both checks `POST` to `{BaseUrl}/api/authorize` with the same fields, under the names
EndPointBlank reads:

| field | what it is |
| --- | --- |
| `client_auth` | the caller's own `Authorization` header, verbatim: who is calling *you* |
| `path` | the **route pattern**, not the URL that was called: `/students/{id}`, never `/students/42` |
| `http_method` | the request method |
| `endpoint_version` | the version `VersionFinder` detected, or `null`. Drives the `Deprecation` and `Sunset` headers |
| `source_ip` | the client address: the first `X-Forwarded-For` hop where present, else the connection's remote address |

Authorization also sends `application`, `target_hostname` and the request `uuid`.

The `path` is recovered from the matched `RouteEndpoint` and normalized to the same form that
endpoint registration publishes. Constraints, defaults, optional markers and catch-all stars
are stripped: `{id:int}` becomes `{id}` and `{**path}` becomes `{path}`. When no route matched,
the concrete path is sent.

Successful **authorization** results are cached in-process for `CacheTtl` seconds. The cache key
is the caller's credential, route pattern, method, application and version, hashed with SHA-256.
**Authentication** is never cached.

A grant also names the service that called you. The authorization reads
`data[0].source_application_environment_id` and `data[0].source_organization_id` from
EndPointBlank's `201` and stores them on the request. They are cached with the rest of the
result, so a cache hit names the caller too. The response, log and error rows written for that
request carry the environment id. Your code can read
`RequestStore.GetSourceOrganizationId()`. Both are cleared before each authorization and at the
start of each request, so a refused request never names an earlier caller.

When the version being called is deprecated, the grant carries a deprecation block. The
middleware then adds RFC 9745 `Deprecation` (`@<unix seconds>`) and RFC 8594 `Sunset` (an HTTP
date) headers to the response. It never overwrites a header the application set itself.

### Error, request/response, and log reporting

`UseEndPointBlank()` adds `ReportInteractionMiddleware`. For each request, it:

- stores the current request in an async-local `RequestStore`, keyed by `X-Request-Id` if
  present, else a new GUID. The reported `path` is `Request.Path` without `PathBase`, as Python
  reports `PATH_INFO` without `SCRIPT_NAME`;
- sends the request payload before the endpoint runs. The body is buffered (up to 1 MiB; a longer
  body is not reported at all, since a cut-off document cannot be masked). Masking runs on the
  whole body first; only the masked body is then pruned by content type when over 10,000 bytes;
- sends the response payload after the endpoint runs, in a `finally`, so it fires even on error
  or when the client disconnects (also during the upload). When the client went away before the
  response was sent, the row records status `499` ("Client Closed Request", .NET-only: WSGI has no
  abort signal) instead of the status the application set, and no error is reported. A client
  that gives up during the upload is seen while the body is captured, so the endpoint does not
  run at all. 499 is best effort: a handler that ignores `RequestAborted` and writes its response
  after the client left is recorded with the status it set;
- sends unhandled exceptions as application errors, then rethrows them. An
  `UnauthorizedException` is rendered as a refusal and never reported, since unauthorized access
  is expected traffic.

`AddEndPointBlank()` also registers an `IExceptionHandler`. With `app.UseExceptionHandler()`, an
exception caught before it reaches the middleware is still reported, and never twice. When
`UseExceptionHandler("/Home/Error")` (or `UseStatusCodePagesWithReExecute`) runs the pipeline again
for the same request, that re-execution is not reported as a second request: the request and
response rows are written once, for the original path, and anything the error page logs carries
the original request's `uuid`. The re-executed endpoint's own EndPointBlank check still runs.
The response row is written when the original endpoint finishes, before the error page runs, so
it records the original endpoint's outcome (`500` for the exception, `404` for the status code),
not the status the error page or its check then sends to the client.

Integration settings are the second argument of `AddEndPointBlank`:

| `EndPointBlankAspNetCoreOptions` | Default | Notes |
|---|---|---|
| `CaptureRequestBody` | `true` | Report the request body. |
| `MaxRequestBodyBytes` | 1 MiB | The longest body that is reported; a longer one is reported as `null`, never cut. |
| `ReportedBodyLimit` | `10000` | After masking, a body over this many bytes is pruned (JSON and XML structurally, anything else as text). |
| `CaptureResponseBody` | `false` | Report text response bodies (masked whole, then cut to 1024 characters). Compressed and non-text bodies are not reported. |
| `MaxResponseBodyBytes` | 64 KiB | The longest response body that is reported; a longer one is reported as `null`, never cut before masking. |
| `RegisterEndpointsOnStartup` | `true` | Register the route table once the application has started. |

Masking and pruning work on the whole captured body, so a body is never pruned or cut before a
rule sees it. The cost is that, with masking rules set, every request body up to
`MaxRequestBodyBytes` is buffered and parsed (once by masking and again by pruning), and so is
every captured response body up to `MaxResponseBodyBytes`. With `LogMode.Direct` this happens on
the request path. Expect CPU and memory per request roughly proportional to the body size, up to
those limits: lower them if your API takes large bodies and you do not need them reported.

You can also call the writers directly, e.g. from a background job:

```csharp
try { RiskyCall(); }
catch (Exception e) { await runtime.Errors.ReportAsync(e); throw; }

await runtime.Logs.InfoAsync("Payment processed", new Dictionary<string, object?> { ["amount"] = 42 });
await runtime.Logs.WarnAsync("Slow query");
await runtime.Logs.ErrorAsync("Database timeout");
await runtime.Logs.FatalAsync("Out of memory");
```

To send `ILogger` output as application logs, add the logger provider:

```csharp
builder.Logging.AddEndPointBlank();
```

It sends entries from `Information` up, except `Microsoft.*` and `System.*` categories, which are
sent from `Warning` up. The SDK's own `EndPointBlank*` categories are never sent. Each entry is
stamped with the current request's caller and path.

The provider always sends through the bounded background queue (500 entries, at most
`WorkerCount` sends in flight), even with `LogMode.Direct`, so a slow log plane cannot pile up
outbound requests; entries beyond the queue are dropped. Log entries are never masked: the
message and, when an exception is logged, its type and message (`data.exception`) are sent as
they are.

With `LogMode.Direct` (the default, as in Python) the middleware sends the request and response
rows inline, so while the log plane is down each request can wait up to about 48 seconds on
retries, holding its request slot. For ASP.NET Core services, prefer `LogMode.Delayed`.

Reports are sent as they are written (`LogMode.Direct`, the default), or queued for
`WorkerCount` background workers per stream (`LogMode.Delayed`). The workers send batches of up
to four, and drop records once 500 are waiting. Call `runtime.FlushAsync()` to wait for the
queue. Writer failures are caught and logged through `ILogger`. They never throw into your
application.

Shutdown is bounded by `ShutdownTimeout` in total. With `AddEndPointBlank()`, the host flushes
the queues when it stops, for at most `ShutdownTimeout` (or the host's own shutdown timeout, if
shorter). `runtime.DisposeAsync()` then waits only for what is left of the same `ShutdownTimeout`
before it cancels the sends in flight and drops what is left; without a host flush first, it waits
for the whole `ShutdownTimeout`. The synchronous
`Dispose()` never blocks: it drops queued reports at once. The process-wide
`EndPointBlankSdk.Current` is never disposed, so call `await EndPointBlankSdk.Current.FlushAsync()`
before your process exits.

### Endpoint registration

`AddEndPointBlank()` publishes your route table once the application has started: every
`RouteEndpoint`, with its HTTP methods and any declared versions. HEAD and OPTIONS are skipped,
and an endpoint without method metadata is published as GET.

```csharp
app.MapGet("/api/v1/users", ...).WithEndPointBlankVersions("1", "2");

[EndPointBlankVersions("1")]
public IActionResult List() => ...;
```

**Declare a version as the number alone: `"1"`, not `"v1"`.** The SDK reads
`Accept: application/vnd.api.v1+json`, `X-Api-Version: v1`, `?version=v1` and `/v1/` all as `"1"`,
and EndPointBlank compares the two strings exactly. An endpoint declared as `"v1"` is still
authorized, but its calls are not counted against that version, and callers never get its
`Deprecation` and `Sunset` headers. With your own `VersionFinder`, declare exactly the strings it
returns.

Versions may be declared more than once. They merge in declaration order without duplicates.
Lifecycle state (Current, Deprecated, ...) is managed in the EndPointBlank portal. To register at
a time you choose instead, set `RegisterEndpointsOnStartup = false` and call
`app.Services.RegisterEndPointBlankEndpointsAsync()`. Outside ASP.NET Core, call
`runtime.Endpoints.RegisterAsync(descriptors)`. Registration never throws: a failure is logged
and the application carries on.

### Data masking

Mask sensitive data **before it leaves your app**. Configure an ordered list of rules. Each rule
targets one field and masks by a JSONPath, a regex, or both. The server-side intake also masks
independently, so this is defense in depth, not a replacement for it.

```csharp
builder.Services.AddEndPointBlank(o =>
{
    o.MaskingRules = new[]
    {
        // Replace any "ssn" field at any depth in the request body.
        new MaskingRule { Target = MaskingTargets.RequestBody, Path = "$..ssn", ReplacementValue = "***" },
        // Keep first/last 4 of a card number in error messages via backreferences.
        new MaskingRule { Target = MaskingTargets.ErrorMessage, Regex = @"(\d{4})-\d{4}-\d{4}-(\d{4})", ReplacementValue = "$1-****-****-$2" },
    };
    // Optional: runs after the rules; last chance to transform the payload.
    o.MaskHook = (payload, recordType) => payload;
});
```

**Rule fields**

- `Target`: exactly one of `request_body`, `request_headers`, `path`, `response_body`,
  `error_message` (`MaskingTargets`).
- `Path`: an optional JSONPath. The supported subset is `$`, `.name`, `['name']`, `[n]`,
  `.*`/`[*]`, and `..name` for recursive descent. Keys are case-sensitive.
- `Regex`: an optional regular expression (.NET syntax, with a one-second match timeout).
- `ReplacementValue`: the replacement string (default `"..."`).
- `Enabled`: default `true`. Set it to `false` to keep a rule defined but skip it.

**Path scopes, regex matches within.**

- With only a `Path`, the selected node is replaced entirely.
- With only a `Regex`, every matching string is replaced.
- With both, the regex is applied only within the node(s) the path selects.

When a `Regex` is present, `ReplacementValue` supports backreferences:

- `$1`, `$2`, … insert capture groups, and `$0` inserts the whole match.
- `$$` inserts a literal `$`.
- An out-of-range or non-participating group expands to `""`.

Masking never throws. Each of these degrades to a no-op:

- an invalid regex;
- a blank, malformed or unsupported path;
- a non-JSON body;
- a missing field.

Stack traces and log messages are never masked.

**Credential and cookie headers are never sent.** Before any rule runs, the request and response
writers drop these headers from their records, whatever their letter case:

- `Authorization`, `Proxy-Authorization`
- `Cookie`, `Set-Cookie`
- `X-Api-Key`, `Api-Key`, `X-Goog-Api-Key`, `Ocp-Apim-Subscription-Key`
- `X-Auth-Token`, `X-Access-Token`, `X-Refresh-Token`, `X-Amz-Security-Token`
- `X-Csrf-Token`, `X-Xsrf-Token`

The list is `SensitiveHeaders`.

## Management API

`EndPointBlank.Management.ManagementClient` calls the EndPointBlank organization management API
(`/api/v1` on the portal). A script or service can use it to set up an organization without the
portal: its API packages, clients, package assignments and direct grants, applications,
environments and runtime credentials, and the clients you manage for your customers.

It is separate from the runtime SDK above, and is configured only by its constructor. The only
credential it sends is a **management API key** (`epb_mk_...`, created in the portal), as
`Authorization: Bearer <key>`, to the portal. Your runtime client ID and secret are never sent to
`/api/v1`, and the management key is never sent to intake. The key is never shown in an
exception, a log line or `ToString()`.

```csharp
using EndPointBlank.Management;

using var mgmt = new ManagementClient(Environment.GetEnvironmentVariable("EPB_MANAGEMENT_KEY")!);
// or new ManagementClient(new ManagementClientOptions { Key = ..., BaseUrl = "https://app.endpointblank.com" })

var org = await mgmt.GetOrganizationAsync();
Console.WriteLine($"{org.Name} {org.Key?.Scope}");   // "read" or "write"
```

Every call is async. The one-page calls take a `CancellationToken`; a `ListAll...Async`
enumeration takes none, so pass one with `.WithCancellation(ct)` on the `await foreach`.
Resources are grouped: `mgmt.ApiPackages`,
`mgmt.Endpoints`, `mgmt.Clients`, `mgmt.Applications`, `mgmt.Environments` and
`mgmt.Credentials`.

### Lists and pagination

Every list has two forms:

- a one-page call returning a `Page<T>`. It holds the items, `NextCursor` and `HasMore`.
  `limit` is 1-100; the server defaults to 50.
- a `ListAll...Async` `IAsyncEnumerable<T>` that fetches page after page as you go.

```csharp
var page = await mgmt.Clients.ListAsync(limit: 20);
foreach (var client in page) Console.WriteLine($"{client.Name} {client.Status}");
if (page.HasMore) page = await mgmt.Clients.ListAsync(limit: 20, after: page.NextCursor);

await foreach (var package in mgmt.ApiPackages.ListAllAsync())   // every page
    Console.WriteLine($"{package.Id} {package.Name}");
```

### Invite a client and assign a package

The key's organization is the target (the provider). The client it invites is the source.

```csharp
var package = await mgmt.ApiPackages.CreateAsync("Orders read");
var endpoint = (await mgmt.Endpoints.ListAsync(version: "1.0.0", limit: 1))[0];
OrganizationEnvironment? production = null;
await foreach (var environment in mgmt.Environments.ListAllAsync())
{
    if (environment.Production == true) { production = environment; break; }
}
await mgmt.ApiPackages.AddEndpointAsync(package.Id!, endpoint.ApplicationId!, production!.Id!,
    endpointId: endpoint.Id);                // omit for every endpoint of the application

var client = await mgmt.Clients.CreateAsync("Globex",
    contacts: new[] { new ContactInput("dev@globex.example", "Ada", "Lee") });
Console.WriteLine(client.InviteCode);        // send this to the client; it accepts in the portal

// Before the client accepts this is recorded as "pending" and applied when it does.
var assignment = await mgmt.Clients.AssignPackageAsync(client.Id!, package.Id!, production.Id!);
```

You can also set up packages and grants in the invite itself:
`CreateAsync(name, packages: new[] { new PackageInput(...) }, grants: new[] { new GrantInput(...) })`.

### Credentials

```csharp
var app = await mgmt.Applications.CreateAsync("Orders",
    new Dictionary<string, string> { [production.Id!] = "https://orders.example" });
var appEnv = (await mgmt.Applications.ListEnvironmentsAsync(app.Id!))[0];
var credential = await mgmt.Credentials.CreateAsync(appEnv.Id!);
StoreSecret(credential.ClientId, credential.ClientSecret);     // shown this once

var rotated = await mgmt.Credentials.RotateAsync(credential.Id!); // the old secret works for the grace window
StoreSecret(rotated.ClientId, rotated.ClientSecret);

await mgmt.Credentials.RevokeAsync(credential.Id!);
```

`ClientSecret` is set only on the answer to a create or a rotate. It is left out of the
credential's `ToString()` and is never logged. Reads return metadata only.

### Managed clients

A managed client is a client organization you create and run for your customer until they claim
it. `ForManagedClient(id)` gives the same application, environment and credential calls, sent
under `/api/v1/clients/<id>/...`:

```csharp
// OwnerEmail (optional) names the person at your customer who will own it;
// change it later with mgmt.Clients.UpdateAsync(managed.Id!, ownerEmail: ...).
var managed = await mgmt.Clients.CreateManagedAsync("Initech", ownerEmail: "owner@initech.example");
var initech = mgmt.ForManagedClient(managed.Id!);

var env = await initech.Environments.CreateAsync("production-eu", "eu.initech.example");
var app = await initech.Applications.CreateAsync("Initech billing",
    new Dictionary<string, string> { [env.Id!] = "https://billing.initech.example" });

await mgmt.Clients.SendClaimInviteAsync(managed.Id!, "owner@initech.example",
    returnTo: "https://app.example.com/welcome");   // optional

// Until they claim it, send its owner into its EndPointBlank portal from your app.
// Mint a link when they click and redirect their browser to it. The link works
// once and expires after 60 seconds: never render it into a page, and mint a new
// one (with a new Idempotency-Key, the default) on every click.
var session = await mgmt.Clients.CreatePortalSessionAsync(managed.Id!,
    returnUrl: "https://app.example.com/welcome");  // optional
return Results.Redirect(session.Url!);
```

`returnTo` and `returnUrl` must each equal, byte for byte, a claim return URL your organization
registered in EndPointBlank. Anything else is refused with 422 (`RequestRefusedException`).
`PortalSession.Url` is left out of its `ToString()`. A portal session is never replayed: a
reused Idempotency-Key throws `IdempotencyReplayUnavailableException`.

### Errors

Every failure throws `ManagementApiException`, or a subclass of it. It carries:

- `Code` and `ApiMessage`;
- `Details` and `Status`;
- `RetryAfter`, on a 429;
- `Method`, `Path` and `Location`.

Match on `Code`. `ErrorCode` lists the documented codes. A code this version does not know is
still raised, with the code as sent.

```csharp
try
{
    await mgmt.Clients.AssignPackageAsync(client.Id!, package.Id!, staging.Id!);
}
catch (ValidationFailedException e) { Console.WriteLine(e.Details); }
catch (PlanLimitException) { /* 402: upgrade the plan */ }
catch (ManagementApiException e) when (e.Code == ErrorCode.NothingPublishedInEnvironment) { ... }
```

| Class | Codes |
|---|---|
| `ManagementAuthenticationException` (401) | `missing_key`, `invalid_key`, `runtime_credential_refused` |
| `PlanLimitException` (402) | `plan_limit` |
| `InsufficientScopeException` (403) | `insufficient_scope` (a read key tried to write) |
| `NotFoundException` (404) | `not_found` |
| `ConflictException` (409) | `idempotency_request_in_progress`, `intake_credential`, `grant_revoked_concurrently` |
| `IdempotencyReplayUnavailableException` (409) | `idempotency_replay_unavailable` |
| `ValidationFailedException` (422) | `validation_failed` |
| `RequestRefusedException` (422) | every other 422 refusal (`has_dependents`, `already_assigned`, `delete_refused`, ...) |
| `RateLimitedException` (429) | `rate_limited` |
| `ServerErrorException` / `ServiceUnavailableException` (5xx / 503) | `internal_server_error` / `audit_unavailable`, `intake_unavailable` |
| `BadRequestException` (400) | `invalid_pagination`, `invalid_idempotency_key`, `bad_request` |
| `ManagementConnectionException` | `connection_error`: no response arrived |
| `InvalidResponseException` | `invalid_response`: a 2xx this SDK could not read |

A non-API error body (an HTML 502 from a proxy, say) is raised with the code `http_<status>`.

### Retries and idempotency

Every POST sends an `Idempotency-Key` header: a generated UUID, or the `idempotencyKey` you pass.
The same key is sent on each automatic retry, so a retried POST runs at most once. A call is
retried up to `MaxRetries` times (default 2; `0` turns retries off):

- a 429, after its `Retry-After` (seconds or an HTTP date). A wait longer than `MaxRetryWait`
  (default 60 seconds) throws `RateLimitedException` instead;
- a 5xx or a request that never got an answer, with backoff (0.5 s doubling, at most 8 s), for
  GET, DELETE and POST. PATCH is never retried this way;
- a POST answered `idempotency_request_in_progress`, with the same key.

A credential create or rotate retried after it already succeeded is answered
`idempotency_replay_unavailable`. The secret is shown only once, so this is thrown as
`IdempotencyReplayUnavailableException` and never retried. Read the credential (`Location` names
it), and rotate it if the secret was lost.

## ASP.NET Core integration

```csharp
using EndPointBlank.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddEndPointBlank(
    o => o.AppName = "students-api",                     // EndPointBlankOptions
    o => o.CaptureResponseBody = true);                  // EndPointBlankAspNetCoreOptions
builder.Services.AddControllers();
builder.Services.AddProblemDetails();
builder.Logging.AddEndPointBlank();                       // optional: ILogger -> application logs
builder.Services.AddHttpClient("orders").AddEndPointBlankTokens();

var app = builder.Build();
app.UseExceptionHandler();
app.UseEndPointBlank();          // after routing (implicit in minimal hosting), before endpoints

app.MapGet("/students/{id:int}", (int id) => new { id })
   .RequireEndPointBlankAuthorization()
   .WithEndPointBlankVersions("1");
app.MapControllers();
app.Run();
```

`AddEndPointBlank()` registers `EndPointBlankRuntime` as a singleton. A runtime you register
first is kept, which is how tests supply one with a stub intake. Inject `EndPointBlankRuntime`
wherever you need the writers, the authorizer or tokens. The static `EndPointBlankSdk.Current`
is a separate, process-wide runtime for code without dependency injection.

## Development

```sh
dotnet restore
dotnet build -warnaserror
dotnet test
```

The tests stand in for intake and the portal with an in-process `HttpMessageHandler`. For
ASP.NET Core, they use `TestServer`. No network access is needed.

### Layout

```
EndPointBlank.sln
src/EndPointBlank/
├── EndPointBlankOptions.cs     # configuration + env fallbacks
├── EndPointBlankRuntime.cs     # one configured instance: tokens, authorizer, writers, registration
├── EndPointBlankSdk.cs         # process-wide default runtime + Version
├── Authorization.cs            # Bearer header for provider calls
├── EndPointBlankTokenHandler.cs# DelegatingHandler attaching tokens
├── IntakeAuthorizer.cs         # /api/authorize (authorize + authenticate)
├── AuthenticationCache.cs      # authorization cache
├── EndpointRegistration.cs     # /api/application_updates
├── RequestStore.cs             # async-local current request
├── DeprecationHeaders.cs, BaseUrlResolver.cs, VersionFinder.cs, RoutePatterns.cs,
│   SensitiveHeaders.cs, TargetUrl.cs
├── Tokens/                     # AccessTokens cache, TokenResult/TokenOutcome
├── Reporting/                  # request/response/error/log writers, delayed queues
├── Masking/                    # MaskingRule + engine (JSONPath subset + regex)
├── Truncation/                 # string/JSON/XML body truncators
├── Internal/                   # intake HTTP (Basic auth, x-epb-sdk, retries)
└── Management/                 # ManagementClient for /api/v1
src/EndPointBlank.AspNetCore/   # middleware, DI extensions, filters/attributes, registrar, logger provider
tests/EndPointBlank.Tests/      # xUnit suite
```

### Releasing

Publishing to nuget.org runs from `.github/workflows/publish.yml` when a GitHub Release is
published. It uses nuget.org Trusted Publishing, so no API key is stored: the job trades its GitHub
OIDC token for a one-hour key just before pushing. It needs a Trusted Publishing policy on nuget.org
for this repo and `publish.yml`, and a repo secret `NUGET_USER` holding the nuget.org profile name
that owns the policy; until `NUGET_USER` exists the workflow logs a warning and skips. To release,
bump `<Version>` in `Directory.Build.props` and the CHANGELOG, merge, then create a release whose
tag is that version with a `v` prefix (`v0.1.0`). The workflow refuses a tag that doesn't match
`<Version>`, then builds, tests, packs and pushes both packages with their symbol packages.

## License

Proprietary. See [LICENSE](LICENSE).

## Links

- Repository: https://github.com/EndPointBlank/end_point_blank_dotnet
