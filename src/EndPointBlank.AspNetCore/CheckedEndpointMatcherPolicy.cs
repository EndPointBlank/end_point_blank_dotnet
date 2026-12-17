using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Matching;

namespace EndPointBlank.AspNetCore;

/// <summary>Endpoint metadata: this endpoint's handler runs its EndPointBlank check itself before the original handler.</summary>
internal sealed class EndPointBlankDelegateEnforced
{
    public static readonly EndPointBlankDelegateEnforced Instance = new();
}

/// <summary>
/// Makes <see cref="EndPointBlankAuthorizedAttribute"/>/<see cref="EndPointBlankAuthenticatedAttribute"/> metadata on a
/// minimal API endpoint enforced by the endpoint itself, wherever routing selects it: every match of such an endpoint
/// is replaced with one whose handler runs the check first. Without it the check depends on
/// <c>UseEndPointBlank()</c> seeing the request, which a re-execution by <c>UseExceptionHandler("/path")</c> or
/// <c>UseStatusCodePagesWithReExecute</c> placed after the middleware never does (it re-runs routing and only the
/// pipeline after itself). The gate answers each check once per request and route, so the middleware and the
/// endpoint never ask intake twice.
/// </summary>
internal sealed class CheckedEndpointMatcherPolicy : MatcherPolicy, IEndpointSelectorPolicy
{
    private readonly ConditionalWeakTable<Endpoint, Endpoint> _checked = new();

    // After the framework's own selector policies, so only the endpoints still in the running are replaced.
    public override int Order => int.MaxValue - 100;

    public bool AppliesToEndpoints(IReadOnlyList<Endpoint> endpoints) => endpoints.Any(PipelineValidationStartupFilter.NeedsMiddleware);

    public Task ApplyAsync(HttpContext httpContext, CandidateSet candidates)
    {
        for (var i = 0; i < candidates.Count; i++)
        {
            if (candidates.IsValidCandidate(i) && candidates[i].Endpoint is { } endpoint && PipelineValidationStartupFilter.NeedsMiddleware(endpoint))
            {
                candidates.ReplaceEndpoint(i, Checked(endpoint), candidates[i].Values);
            }
        }

        return Task.CompletedTask;
    }

    private Endpoint Checked(Endpoint endpoint) =>
        _checked.GetValue(endpoint, e => ReportInteractionMiddleware.CheckedEndpoint(
            e, e.Metadata.GetMetadata<IEndPointBlankCheckMetadata>()!.Check, EndPointBlankDelegateEnforced.Instance));
}
