using Nadlan.Core.Deals;
using Nadlan.Persistence.MySql.Deals;

namespace Nadlan.Host.Deals;

/// <summary>
/// The deals module (owner + Alon, 2026-11-23; migration 031): the office's deals pages and the parties' portal. The rest of
/// the app knows it through <see cref="AddDealsModule"/> and <see cref="MapDealsEndpoints"/> - one line each - plus the two
/// file targets (Deal, DealTask) in AccessPolicy and the two pages in AppPages.
/// </summary>
public static class DealsModule
{
    public static IServiceCollection AddDealsModule(this IServiceCollection services)
    {
        services.AddSingleton<IDealStore, MySqlDealStore>();
        services.AddSingleton<DealService>();
        return services;
    }

    public static void MapDealsEndpoints(this IEndpointRouteBuilder app)
    {
        DealEndpoints.Map(app);
        PortalEndpoints.Map(app);
    }
}
