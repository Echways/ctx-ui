using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace CtxUi.Extensions;

public sealed record CabinetIdentity(string Issuer, string Subject);

public interface ICabinetBinding
{
    Task<Guid?> ResolveAsync(CabinetIdentity identity, CancellationToken cancellationToken);
}

[JsonConverter(typeof(JsonStringEnumConverter<CabinetAccess>))]
public enum CabinetAccess
{
    Active,
    Disabled,
    Expired,
    Exhausted
}

public sealed record CabinetProfile(Guid Id, string Name, CabinetAccess Access, DateTimeOffset? ExpiresAt,
    int? RatePerMinute, int? MaxConcurrency, int? QuotaCalls, int? MaxDevices, bool DirectKey,
    long UsedCalls, DateTimeOffset? QuotaResetsAt);

public sealed record CabinetContext(CabinetIdentity Identity, CabinetProfile Profile);

public sealed class CabinetRoutes
{
    private readonly Action<string, string, Func<CabinetContext, HttpContext, Task<IResult>>> _map;

    internal CabinetRoutes(Action<string, string, Func<CabinetContext, HttpContext, Task<IResult>>> map)
    {
        _map = map;
    }

    public void MapPage<TPage>(string pattern) where TPage : IComponent
    {
        if (typeof(TPage).IsDefined(typeof(RouteAttribute), inherit: false))
            throw new InvalidOperationException("A cabinet page must be registered without an @page directive.");

        MapGet(pattern, (cabinet, _) => Task.FromResult<IResult>(
            new RazorComponentResult<TPage>(new { Cabinet = cabinet })));
    }

    public void MapGet(string pattern, Func<CabinetContext, HttpContext, Task<IResult>> handler)
    {
        _map(HttpMethods.Get, pattern, handler);
    }

    public void MapPost(string pattern, Func<CabinetContext, HttpContext, Task<IResult>> handler)
    {
        _map(HttpMethods.Post, pattern, handler);
    }
}
