using System.Net.Http.Headers;
using System.Reflection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using WhoFights.Auth.Options;
using WhoFights.Auth.Services;
using WhoFights.Data;
using WhoFights.Web;

var builder = WebApplication.CreateBuilder(args);

builder
    .AddDevelopmentUserSecrets("aspnet-WhoFights.Auth-8b3f1c7e-2d4a-4b9e-9f6c-1a5e7d3c8b2f")
    .AddWhoFightsDb()
    .AddWhoFightsWebDefaults(
        swaggerTitle: "WhoFights Auth",
        swaggerDescription: "Google sign-in and JWT issuance for WhoFights's other services.",
        entryAssembly: Assembly.GetExecutingAssembly());

builder.Services.AddIdentityCore<IdentityUser>(options =>
    {
        options.Password.RequireDigit = false;
        options.Password.RequireLowercase = false;
        options.Password.RequireUppercase = false;
        options.Password.RequireNonAlphanumeric = false;
        options.Password.RequiredLength = 10;
    })
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddSignInManager()
    .AddDefaultTokenProviders();

var jwtOptions = builder.AddWhoFightsJwtAuth();
builder.Services.AddSingleton(jwtOptions);
builder.Services.AddSingleton<JwtTokenService>();

builder.Services.Configure<GoogleOptions>(builder.Configuration.GetSection(GoogleOptions.SectionName));

var frontendOptions = builder.Configuration.GetSection(FrontendOptions.SectionName).Get<FrontendOptions>()
    ?? throw new InvalidOperationException("Frontend configuration section is missing.");
if (string.IsNullOrWhiteSpace(frontendOptions.BaseUrl))
    throw new InvalidOperationException("Frontend:BaseUrl is not configured.");
builder.Services.AddSingleton(Options.Create(frontendOptions));

var resendOptions = builder.Configuration.GetSection(ResendOptions.SectionName).Get<ResendOptions>()
    ?? throw new InvalidOperationException("Resend configuration section is missing.");
if (string.IsNullOrWhiteSpace(resendOptions.ApiKey) || string.IsNullOrWhiteSpace(resendOptions.FromAddress))
    throw new InvalidOperationException("Resend:ApiKey / Resend:FromAddress is not configured.");
builder.Services.AddSingleton(Options.Create(resendOptions));

builder.Services.AddHttpClient<IEmailSender, ResendEmailSender>(client =>
{
    client.BaseAddress = new Uri("https://api.resend.com/");
    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", resendOptions.ApiKey);
});
builder.Services.AddHttpClient<GoogleTokenVerifier>(client =>
{
    client.BaseAddress = new Uri("https://oauth2.googleapis.com/");
});

var app = builder.Build();

app.UseWhoFightsPipeline();

app.MapGet("/", () => Results.Ok(new { status = "ok", service = "WhoFights.Auth" }));
app.MapControllers();

app.Run();
