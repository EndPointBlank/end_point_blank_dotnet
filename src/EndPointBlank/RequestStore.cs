using System.Text.Json.Nodes;

namespace EndPointBlank;

/// <summary>
/// What the SDK knows about the request being served: its correlation id, the caller an authorization
/// named, and any deprecation to announce. One instance per request.
/// </summary>
public sealed class RequestState
{
    internal RequestState(InboundRequest request, string uuid)
    {
        Request = request;
        Uuid = uuid;
    }

    /// <summary>The request.</summary>
    public InboundRequest Request { get; }

    /// <summary>The id that correlates this request's request, response, log and error rows.</summary>
    public string Uuid { get; }

    /// <summary>The matched route pattern (e.g. <c>/students/{id}</c>), once routing has run.</summary>
    public string? RoutePattern { get; set; }

    /// <summary>The calling service's application environment, from a granted authorization.</summary>
    public string? SourceApplicationEnvironmentId { get; set; }

    /// <summary>The calling organization's EndPointBlank id, from a granted authorization.</summary>
    public string? SourceOrganizationId { get; set; }

    /// <summary>The authorize answer's <c>deprecation</c> block, turned into <c>Deprecation</c>/<c>Sunset</c> headers.</summary>
    public JsonObject? Deprecation { get; set; }

    internal bool Ended { get; set; }
}

/// <summary>
/// The current request, carried in an <see cref="AsyncLocal{T}"/> for the duration of the request.
/// </summary>
/// <remarks>
/// Everything derived from a request lives inside its <see cref="RequestState"/>, and that state is
/// closed when the request ends: work that outlives the request (a background task started from it)
/// reads <c>null</c> rather than the previous caller's id. Outside a request the setters are no-ops
/// and the getters answer <c>null</c>.
/// </remarks>
public static class RequestStore
{
    private static readonly AsyncLocal<RequestState?> CurrentState = new();

    /// <summary>The current request's state, or <c>null</c> outside a request.</summary>
    public static RequestState? Current
    {
        get
        {
            var state = CurrentState.Value;
            return state is { Ended: false } ? state : null;
        }
    }

    /// <summary>
    /// Starts a request: the id is the <c>X-Request-Id</c> header when present, else a new GUID. Any caller
    /// named before is dropped. Dispose the answer when the request ends.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <returns>A scope that ends the request when disposed.</returns>
    public static IDisposable Begin(InboundRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var requestId = request.Header("X-Request-Id");
        var state = new RequestState(request, string.IsNullOrEmpty(requestId) ? Guid.NewGuid().ToString() : requestId);
        var previous = CurrentState.Value;
        CurrentState.Value = state;
        return new Scope(state, previous);
    }

    /// <summary>
    /// Continues <paramref name="state"/>'s request (same request, correlation id, caller and deprecation) in a
    /// new scope, e.g. when ASP.NET Core re-executes the pipeline for the same request after the first scope ended.
    /// </summary>
    internal static IDisposable Resume(RequestState state)
    {
        var resumed = new RequestState(state.Request, state.Uuid)
        {
            RoutePattern = state.RoutePattern,
            SourceApplicationEnvironmentId = state.SourceApplicationEnvironmentId,
            SourceOrganizationId = state.SourceOrganizationId,
            Deprecation = state.Deprecation,
        };
        var previous = CurrentState.Value;
        CurrentState.Value = resumed;
        return new Scope(resumed, previous);
    }

    /// <summary>Ends the current request, if any.</summary>
    public static void Clear()
    {
        var state = CurrentState.Value;
        if (state is not null)
        {
            state.Ended = true;
        }

        CurrentState.Value = null;
    }

    /// <summary>The current request, or <c>null</c>.</summary>
    /// <returns>The request.</returns>
    public static InboundRequest? GetRequest() => Current?.Request;

    /// <summary>The current request's correlation id, or <c>null</c>.</summary>
    /// <returns>The id.</returns>
    public static string? GetUuid() => Current?.Uuid;

    /// <summary>The calling service's application environment, or <c>null</c>.</summary>
    /// <returns>The id.</returns>
    public static string? GetSourceApplicationEnvironmentId() => Current?.SourceApplicationEnvironmentId;

    /// <summary>Records the calling service's application environment; a no-op outside a request.</summary>
    /// <param name="id">The id.</param>
    public static void SetSourceApplicationEnvironmentId(string? id)
    {
        if (Current is { } state)
        {
            state.SourceApplicationEnvironmentId = id;
        }
    }

    /// <summary>
    /// The calling organization's EndPointBlank id (<c>data[0].source_organization_id</c> of the authorize
    /// answer), or <c>null</c> when intake is older than that field or the organization has no id there.
    /// </summary>
    /// <returns>The id.</returns>
    public static string? GetSourceOrganizationId() => Current?.SourceOrganizationId;

    /// <summary>Records the calling organization's id; a no-op outside a request.</summary>
    /// <param name="id">The id.</param>
    public static void SetSourceOrganizationId(string? id)
    {
        if (Current is { } state)
        {
            state.SourceOrganizationId = id;
        }
    }

    /// <summary>The authorize answer's deprecation block, or <c>null</c>.</summary>
    /// <returns>The block.</returns>
    public static JsonObject? GetDeprecation() => Current?.Deprecation;

    /// <summary>Records a deprecation block for the response headers; a no-op outside a request.</summary>
    /// <param name="deprecation">The block.</param>
    public static void SetDeprecation(JsonObject? deprecation)
    {
        if (Current is { } state)
        {
            state.Deprecation = deprecation;
        }
    }

    private sealed class Scope : IDisposable
    {
        private readonly RequestState _state;
        private readonly RequestState? _previous;
        private bool _disposed;

        public Scope(RequestState state, RequestState? previous)
        {
            _state = state;
            _previous = previous;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _state.Ended = true;
            CurrentState.Value = _previous is { Ended: false } ? _previous : null;
        }
    }
}
