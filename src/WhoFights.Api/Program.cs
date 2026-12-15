using System.Reflection;
using WhoFights.Api.Services;
using WhoFights.Web;

var builder = WebApplication.CreateBuilder(args);

builder
    .AddDevelopmentUserSecrets("aspnet-WhoFights.Api-a9fd289b-e2dc-48bb-a17b-225a95fd8593")
    .AddWhoFightsDb(noTrackingByDefault: true)
    .AddWhoFightsWebDefaults(
        swaggerTitle: "WhoFights API",
        swaggerDescription: "Read-only feed of upcoming combat sports events (UFC, ONE, RIZIN, BKFC, and other tracked promotions), scraped from Tapology. No authentication required.",
        entryAssembly: Assembly.GetExecutingAssembly(),
        enableCompressionAndCache: true);

builder.AddWhoFightsJwtAuth();
builder.Services.AddDatabaseDeveloperPageExceptionFilter();
builder.Services.AddScoped<RankingBadges>();

var app = builder.Build();

app.UseWhoFightsPipeline(
    useCompressionAndCache: true,
    onDevelopment: a => a.UseMigrationsEndPoint());

app.MapGet("/", () => Results.Redirect("/api/health"));
app.MapControllers();

app.Run();
