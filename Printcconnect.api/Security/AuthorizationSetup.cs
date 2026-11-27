using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Routing;

namespace Printcconnect.api.Security;

// Requires an active membership in the {companyId} route value with one of the allowed roles.
public sealed class TenantAccessRequirement(params string[] allowedRoles) : IAuthorizationRequirement
{
    public IReadOnlyCollection<string> AllowedRoles { get; } = allowedRoles;
}

// Requires an active (not locked out) account holding the SuperAdmin role.
public sealed class PlatformAdminRequirement : IAuthorizationRequirement { }

public sealed class TenantAccessHandler(AccessResolver resolver, ILogger<TenantAccessHandler> log)
    : AuthorizationHandler<TenantAccessRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, TenantAccessRequirement requirement)
    {
        if (context.Resource is not HttpContext http) return;
        if (!int.TryParse(http.GetRouteValue("companyId") as string, out var companyId)) return;

        var access = await resolver.ResolveAsync(context.User);
        var reason = access.DenyTenantReason(companyId)
                     ?? (requirement.AllowedRoles.Contains(access.TenantRole!) ? null
                         : $"role '{access.TenantRole}' not permitted (needs {string.Join("/", requirement.AllowedRoles)})");

        if (reason is null) { context.Succeed(requirement); return; }
        log.LogWarning("Tenant access denied: user {UserId} company {CompanyId} {Method} {Path}: {Reason}",
            access.UserId, companyId, http.Request.Method, http.Request.Path, reason);
    }
}

public sealed class PlatformAdminHandler(AccessResolver resolver, ILogger<PlatformAdminHandler> log)
    : AuthorizationHandler<PlatformAdminRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, PlatformAdminRequirement requirement)
    {
        var access = await resolver.ResolveAsync(context.User);
        if (access.IsSuperAdmin) { context.Succeed(requirement); return; }
        var path = (context.Resource as HttpContext)?.Request.Path.Value;
        log.LogWarning("Platform access denied: user {UserId} {Path}", access.UserId, path);
    }
}

public static class AuthorizationSetup
{
    public static IServiceCollection AddPcStoreAuthorization(this IServiceCollection services)
    {
        services.AddScoped<AccessResolver>();
        services.AddScoped<IAuthorizationHandler, TenantAccessHandler>();
        services.AddScoped<IAuthorizationHandler, PlatformAdminHandler>();

        services.AddAuthorization(options =>
        {
            AuthorizationPolicy Build(IAuthorizationRequirement requirement) =>
                new AuthorizationPolicyBuilder(IdentityConstants.BearerScheme)
                    .RequireAuthenticatedUser()
                    .AddRequirements(requirement)
                    .Build();

            options.AddPolicy(Policies.TenantAnyRole, Build(new TenantAccessRequirement(AppRoles.Admin, AppRoles.Manager, AppRoles.Staff)));
            options.AddPolicy(Policies.TenantManagerOrAdmin, Build(new TenantAccessRequirement(AppRoles.Admin, AppRoles.Manager)));
            options.AddPolicy(Policies.TenantAdmin, Build(new TenantAccessRequirement(AppRoles.Admin)));
            options.AddPolicy(Policies.PlatformSuperAdmin, Build(new PlatformAdminRequirement()));
        });
        return services;
    }

    // Fail fast at startup if any /tenant or /platform endpoint is mapped without its policy,
    // so a forgotten endpoint can never silently expose tenant data.
    public static void AssertRouteProtection(this IEndpointRouteBuilder app)
    {
        var problems = new List<string>();
        foreach (var endpoint in app.DataSources.SelectMany(d => d.Endpoints).OfType<RouteEndpoint>())
        {
            var route = "/" + (endpoint.RoutePattern.RawText ?? string.Empty).TrimStart('/');
            var policies = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(a => a.Policy).ToHashSet();
            if (route.StartsWith("/tenant", StringComparison.OrdinalIgnoreCase) && !policies.Contains(Policies.TenantAnyRole))
                problems.Add(route);
            if (route.StartsWith("/platform", StringComparison.OrdinalIgnoreCase) && !policies.Contains(Policies.PlatformSuperAdmin))
                problems.Add(route);
        }
        if (problems.Count > 0)
            throw new InvalidOperationException("Unprotected routes: " + string.Join(", ", problems.Distinct()));
    }
}
