using Nadlan.Config.MySql;
using Nadlan.Host.Activity;
using Nadlan.Host.Analytics;
using Nadlan.Host.Video;
using Nadlan.Host.Admin;
using Nadlan.Host.Assets;
using Nadlan.Host.Auth;
using Nadlan.Host.Cadastre;
using Nadlan.Host.Composition;
using Nadlan.Host.Configuration;
using Nadlan.Host.Contacts;
using Nadlan.Host.Errors;
using Nadlan.Host.Files;
using Nadlan.Host.Places;
using Nadlan.Host.Geo;
using Nadlan.Host.Health;
using Nadlan.Host.Machine;
using Nadlan.Host.Parcels;
using Nadlan.Host.Portfolios;
using Nadlan.Host.Presentation;
using Nadlan.Host.Reference;
using Nadlan.Host.Work;
using Nadlan.Host.Deals;
using Nadlan.Persistence.MySql;

var builder = WebApplication.CreateBuilder(args);

// Bootstrap: the connection string is the only secret. The schema is owned by Nadlan.DbTool (update-db.ps1);
// the app only refuses to start against an out-of-date schema. Then DB-backed config, env vars last so they win.
var db = MySqlDatabase.FromEnvironment();
await new SchemaMigrator(db).EnsureUpToDateAsync();
await MySqlAppConfigLoader.AddDbBackedConfigAsync(builder.Configuration, db.ConnectionString,
    new AppConfigLoaderOptions(MsKey: "host", MsRootSectionName: NadlanOptions.SectionName, SeedCommonWhenMissing: true));
builder.Configuration.AddEnvironmentVariables();
ConfigAdmin.EnsureStartupSettings(builder.Configuration); // a bad stored value: stop here with the fix, not an error on every request

builder.Services.Configure<NadlanOptions>(builder.Configuration.GetSection(NadlanOptions.SectionName));
builder.Services.AddNadlanPersistence(db);
builder.Services.AddNadlanServices();
builder.Services.AddNadlanFileStorage(builder.Configuration);
builder.Services.AddNadlanVideo(builder.Configuration); // large videos made light (AWS MediaConvert, migration 028)
builder.Services.AddNadlanAuth(builder.Configuration, db);
builder.Services.AddMachineAdmin(); // server pages: workload/restarts, web files + hot patches, app_config
// A request the endpoint can't bind (malformed JSON, "abc" for a number) throws, so ApiErrorMiddleware answers with the
// usual { error, message } instead of an empty 400.
builder.Services.Configure<Microsoft.AspNetCore.Routing.RouteHandlerOptions>(o => o.ThrowOnBadRequest = true);

var app = builder.Build();

app.Use(app.Services.GetRequiredService<RequestCounter>().Wrap); // first: counts every request and 5xx for the server page
app.UseMiddleware<ApiErrorMiddleware>();
app.UseNadlanAuth(); // default files, page guard, static files, authentication, authorization, CSRF, forced password change

app.MapHealthEndpoints();
app.MapAuthEndpoints();
app.MapUserAdminEndpoints();
app.MapImporterEndpoints();
app.MapClientConfigEndpoints();
app.MapReferenceEndpoints();
app.MapParcelEndpoints();
app.MapAssetEndpoints();
app.MapAssetTableEndpoints();
app.MapSeaDistanceEndpoints();
app.MapCadastreEndpoints(); // owners & sales from the Cadastre's lawyer service, Admin only (Nadlan.Host/Cadastre, migration 031)
app.MapParcelCadastreEndpoints(); // Cadastre stage checks of existing Parcels and the "Cadastre changes" review, Admin only (migration 034)
app.MapContactEndpoints();
app.MapPortfolioEndpoints();
app.MapFileEndpoints();
app.MapVideoEndpoints(); // a video's conversion, frames and heights (File details)
app.MapFileDetailsEndpoints(); // N3: what is inside a photo / video (File details)
app.MapMapDropEndpoints(); // Map drop: drop media on the map, inspect, assign to Parcels, video time frames
app.MapPresentationEndpoints();
app.MapPresentationLinkEndpoints(); // public presentation links (Nadlan.Host/Presentation/PresentationLinkEndpoints.cs)
app.MapActivityEndpoints();
app.MapAdminEndpoints();
app.MapMachineEndpoints();
app.MapMapLinkEndpoints(); // "paste a Google Maps link": follows a short share link (Google hosts only)
app.MapWorkEndpoints(); // work requests for contractors (Nadlan.Host/Work)
app.MapDealsEndpoints(); // deals: the office's pages and the parties' portal (Nadlan.Host/Deals)
app.MapAnalyticsEndpoints(); // in-house analytics: the reports (Nadlan.Host/Analytics); the page sends to /api/present-link/events

app.Run();
