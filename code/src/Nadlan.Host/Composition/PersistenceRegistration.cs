using Nadlan.Core.Activity;
using Nadlan.Core.Assets;
using Nadlan.Core.Contacts;
using Nadlan.Core.Files;
using Nadlan.Core.GeographicAreas;
using Nadlan.Core.Parcels;
using Nadlan.Core.Places;
using Nadlan.Core.Portfolios;
using Nadlan.Core.Reference;
using Nadlan.Core.Security;
using Nadlan.Persistence.MySql;
using Nadlan.Persistence.MySql.Activity;
using Nadlan.Persistence.MySql.Assets;
using Nadlan.Persistence.MySql.Contacts;
using Nadlan.Persistence.MySql.Files;
using Nadlan.Persistence.MySql.GeographicAreas;
using Nadlan.Persistence.MySql.Parcels;
using Nadlan.Persistence.MySql.Places;
using Nadlan.Persistence.MySql.Portfolios;
using Nadlan.Persistence.MySql.Reference;
using Nadlan.Persistence.MySql.Security;

namespace Nadlan.Host.Composition;

public static class PersistenceRegistration
{
    public static IServiceCollection AddNadlanPersistence(this IServiceCollection services, MySqlDatabase db)
    {
        services.AddSingleton(db);
        services.AddSingleton<IParcelStore, MySqlParcelStore>();
        services.AddSingleton<Nadlan.Core.Editing.IEditVersionStore, Nadlan.Persistence.MySql.Editing.MySqlEditVersionStore>();
        services.AddSingleton<IGeographicAreaStore, MySqlGeographicAreaStore>();
        services.AddSingleton<ICountryStore, MySqlCountryStore>();
        services.AddSingleton<IAssetStore, MySqlAssetStore>();
        services.AddSingleton<IAssetTableStore, MySqlAssetTableStore>();
        services.AddSingleton<IContactStore, MySqlContactStore>();
        services.AddSingleton<IPortfolioStore, MySqlPortfolioStore>();
        services.AddSingleton<IReferenceDataStore, MySqlReferenceDataStore>();
        services.AddSingleton<IFileAttachmentStore, MySqlFileAttachmentStore>();
        services.AddSingleton<IMapDropStore, MySqlMapDropStore>();
        services.AddSingleton<ISeaDistanceStore, MySqlSeaDistanceStore>();
        services.AddSingleton<Nadlan.Core.Cadastre.ICadastreStore, Nadlan.Persistence.MySql.Cadastre.MySqlCadastreStore>(); // owners & sales (031)
        services.AddSingleton<IParcelCadastreStore, MySqlParcelCadastreStore>(); // Cadastre stage, polygon changes for review (034)
        services.AddSingleton<IAgentShareStore, MySqlAgentShareStore>();
        services.AddSingleton<IFileTargetResolver, MySqlFileTargetResolver>();
        services.AddSingleton<MySqlActivityLog>();
        services.AddSingleton<IActivityLog>(sp => new Nadlan.Host.Activity.BestEffortActivityLog(
            sp.GetRequiredService<MySqlActivityLog>(), sp.GetRequiredService<ILogger<Nadlan.Host.Activity.BestEffortActivityLog>>(),
            sp.GetRequiredService<IHttpContextAccessor>()));
        services.AddSingleton<IParcelLegalOwnerStore, MySqlParcelLegalOwnerStore>();
        services.AddSingleton<IAssetContactStore, MySqlAssetContactStore>();
        services.AddSingleton<IReferenceAdminStore, MySqlReferenceAdminStore>();
        services.AddSingleton<IUserStore, MySqlUserStore>();
        services.AddSingleton<IRoleStore, MySqlRoleStore>();
        services.AddSingleton<IResourceAccessStore, MySqlResourceAccessStore>();
        services.AddSingleton<IPasswordTokenStore, MySqlPasswordTokenStore>();
        services.AddSingleton<IAccessStore, MySqlAccessStore>();
        services.AddSingleton<IApiTokenStore, MySqlApiTokenStore>();
        return services;
    }

    public static IServiceCollection AddNadlanServices(this IServiceCollection services)
    {
        services.AddSingleton<ParcelService>();
        services.AddSingleton<AssetService>();
        services.AddSingleton<AssetTableService>();
        // Read once at startup, like every setting (Admin > Settings: "restart to apply").
        services.AddSingleton(sp => sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Nadlan.Host.Configuration.NadlanOptions>>().Value.Places.ToSettings());
        services.AddSingleton<SeaDistanceService>();
        services.AddSingleton<ParcelCadastreService>(); // Cadastre stage from the polygon importer, checks of existing Parcels, the review (033)
        services.AddSingleton<Nadlan.Core.Cadastre.CadastreService>();
        services.AddSingleton<Nadlan.Host.Cadastre.CadastreLocationGuard>(); // "only from Greece" for the Cadastre's documents site (owner, 2026-11-29)
        services.AddSingleton<AgentShareService>();
        services.AddSingleton<AssetCreatorService>();
        services.AddSingleton<ContactService>();
        services.AddSingleton<PortfolioService>();
        services.AddSingleton<LegalOwnerService>();
        services.AddSingleton<AssetContactService>();
        services.AddSingleton<ReferenceAdminService>();
        services.AddSingleton<AccessPolicy>();
        services.AddSingleton<ParcelDeletionService>();
        // The last good map overview is saved in the state directory and served from it after a restart.
        services.AddSingleton(sp => new Nadlan.Host.Parcels.ParcelCoverageService(sp.GetRequiredService<IParcelStore>(),
            sp.GetRequiredService<ILogger<Nadlan.Host.Parcels.ParcelCoverageService>>(),
            Nadlan.Host.Parcels.ParcelCoverageService.DefaultSnapshotPath(sp.GetRequiredService<IHostEnvironment>().ContentRootPath)));
        services.AddHostedService(sp => sp.GetRequiredService<Nadlan.Host.Parcels.ParcelCoverageService>());
        services.AddSingleton<AuthService>();
        services.AddSingleton<UserAdminService>();
        Nadlan.Host.Deals.DealsModule.AddDealsModule(services); // deals and the parties' portal (Nadlan.Host/Deals, migration 031)
        Nadlan.Host.Work.WorkModule.AddWorkModule(services); // work requests for contractors: its stores and services (Nadlan.Host/Work)
        Nadlan.Host.Presentation.PresentationLinkEndpoints.AddPresentationLinks(services); // public presentation links (migration 025)
        Nadlan.Host.Analytics.AnalyticsModule.AddAnalytics(services); // in-house analytics of public links: its store, geo, job (Nadlan.Host/Analytics)
        return services;
    }
}
