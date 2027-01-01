# Changelog

## 0.1.1

### Fixed

- **Documentation.** The endpoint registration examples declared versions as `"v1"`, which never
  matches the `"1"` that `VersionFinder` reads from a request. They now use `"1"`, and the README
  says why. An endpoint already registered as `"v1"` should change to `"1"`: until it does, its calls
  are not counted against that version and its `Deprecation` and `Sunset` headers are never sent.
- **Package README.** The copy shown on nuget.org no longer says the packages are not yet published.

## 0.1.0

First release of the .NET SDK. It ports the Python SDK (0.14.0) and keeps its wire contract:
the same intake paths, field names, `x-epb-sdk` header (`dotnet/0.1.0`) and HTTP Basic
authentication to intake, and the same management API paths, headers and error codes.

### Added

- **Configuration.** `EndPointBlankOptions` falls back to the `ENDPOINTBLANK_*` environment
  variables at read time. It covers:
  - `ClientId`, `ClientSecret`, `AppName` and `Environment`;
  - the control-plane `BaseUrl` and log-plane `LogBaseUrl`, which refuse a value ending in `/api`;
  - `CacheTtl` (`0` disables the cache, a negative value throws);
  - `TokenTtl`, `LogMode`/`WorkerCount`, `VersionFinder`, `ApplicationVersion` and
    `TrustProxyHeaders`;
  - `DeriveBaseUrlFromClientId`, off by default. It uses `https://<slug>.in.endpointblank.com`
    for a slug-prefixed client ID.

  `EndPointBlankRuntime.Configure` applies a change atomically.
- **Outbound access tokens.** `Authorization.HeaderAsync(url)` answers `Bearer <token>` minted
  for the URL. Userinfo, query and fragment are stripped. Tokens are cached per application
  environment, matched by longest prefix, and refreshed when two minutes remain. When no token
  can be minted, it throws `TokenUnavailableException` with a `TokenOutcome`, and never falls
  back to Basic credentials. `EndPointBlankTokenHandler` attaches the token to any
  `HttpClient`, and drops it on a 401.
- **Inbound authorization.** `IntakeAuthorizer.AuthorizeAsync` (cached) and
  `AuthenticateAsync` (never cached) send the route pattern, `http_method`, `client_auth`,
  `endpoint_version` and `source_ip`. A grant records the caller's source application
  environment id, its organization id and any deprecation block on the request.
  `UnauthorizedException` carries intake's status, or 503 when intake never answered.
- **Reporting.** Request, response, error and log writers go to the log plane, directly or
  through bounded background queues (`LogMode.Delayed`). Each record:
  - is stamped with the request id, caller, path and method;
  - is stripped of credential and cookie headers;
  - passes through client-side masking rules (JSONPath subset plus regex with backreferences)
    and an optional hook.

  Masking always runs on the whole body. Only then are request bodies over 10,000 bytes pruned
  (structurally for JSON and XML; pruned JSON is always valid JSON). A request body over
  `MaxRequestBodyBytes` is not reported rather than cut mid-document. Python never prunes request
  bodies at all. Response bodies are likewise masked whole and only then cut to 1024 characters
  (Python cuts first); compressed, non-text, or over-`MaxResponseBodyBytes` response bodies are not
  reported.
- **Deprecation headers.** RFC 9745 `Deprecation` and RFC 8594 `Sunset` headers come from the
  grant's deprecation block. They never overwrite a header the application set.
- **Endpoint registration.** `EndpointRegistration.RegisterAsync` posts to
  `/api/application_updates`.
- **Management API.** `ManagementClient` covers every `/api/v1` resource: API packages,
  endpoints, clients (invites, managed clients with `owner_email`, claim invites, portal
  sessions, package assignments, direct grants), applications, environments and credentials,
  plus `ForManagedClient(id)` scoping. Calls are async with `CancellationToken`, and every list
  has an `IAsyncEnumerable` form. POSTs carry an Idempotency-Key, reused across retries. 429s,
  5xx and lost connections are retried, and PATCH is never retried after a failure. Errors are
  typed by code and status. The key is redacted everywhere.
- **ASP.NET Core** (`EndPointBlank.AspNetCore`):
  - `services.AddEndPointBlank(...)` and `app.UseEndPointBlank()`;
  - `RequireEndPointBlankAuthorization()`/`RequireEndPointBlankAuthentication()` endpoint
    filters, and `[EndPointBlankAuthorized]`/`[EndPointBlankAuthenticated]` for MVC. On a minimal
    API endpoint the attributes need `UseEndPointBlank()` after routing; the application refuses
    to start otherwise, so they never fail open. The endpoint routing selects also runs the check
    before its handler, so a re-execution by an error handler placed after `UseEndPointBlank()` is
    checked too. CORS preflights are left to `UseCors()`, and one that no CORS policy answers is checked
    before the handler runs;
  - `WithEndPointBlankVersions(...)`/`[EndPointBlankVersions]`;
  - endpoint registration from `EndpointDataSource` at startup;
  - an `IExceptionHandler` that reports once;
  - `IHttpClientBuilder.AddEndPointBlankTokens()`;
  - `logging.AddEndPointBlank()`, an `ILoggerProvider` that sends application logs.

### Intentional differences from Python

- Intake calls have one ~8 s budget per attempt covering connect and read (with a 3 s connect
  timeout), in place of Python's separate 3 s connect and 5 s read timeouts. In practice the
  two behave the same.
- Request bodies are masked whole and then pruned to `ReportedBodyLimit`; response bodies are
  masked whole and then cut to 1024 characters (Python cuts first). See Reporting above.
- The `ILogger` provider (which Python has no counterpart of) always sends through the bounded
  queue, whatever `LogMode` is.
