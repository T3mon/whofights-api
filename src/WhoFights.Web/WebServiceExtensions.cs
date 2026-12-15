using System.IdentityModel.Tokens.Jwt;
using System.IO.Compression;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using WhoFights.Data;
using WhoFights.Data.Options;

namespace WhoFights.Web;

public static class WebServiceExtensions
{
    public const string FrontendCorsPolicy = "Frontend";

    public static WebApplicationBuilder AddDevelopmentUserSecrets(this WebApplicationBuilder builder, string secretsId)
    {
        if (builder.Environment.IsDevelopment())
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Microsoft", "UserSecrets", secretsId);
            if (Directory.Exists(dir))
                builder.Configuration.AddJsonFile(new PhysicalFileProvider(dir), "secrets.json", optional: true, reloadOnChange: false);
        }
        return builder;
    }

    public static WebApplicationBuilder AddWhoFightsDb(this WebApplicationBuilder builder, bool noTrackingByDefault = false)
    {
        var cs = builder.Configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");
        builder.Services.AddDbContextPool<ApplicationDbContext>(options =>
        {
            options.UseNpgsql(cs);
            if (noTrackingByDefault) options.UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking);
        });
        return builder;
    }

    public static JwtOptions AddWhoFightsJwtAuth(this WebApplicationBuilder builder)
    {
        var jwt = builder.Configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>()
            ?? throw new InvalidOperationException("Jwt configuration section is missing.");
        if (string.IsNullOrWhiteSpace(jwt.SigningKey))
            throw new InvalidOperationException("Jwt:SigningKey is not configured.");

        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(o =>
            {
                o.MapInboundClaims = false;
                o.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = jwt.Issuer,
                    ValidAudience = jwt.Audience,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.SigningKey)),
                };
            });
        builder.Services.AddAuthorization();
        return jwt;
    }

    public static WebApplicationBuilder AddWhoFightsWebDefaults(
        this WebApplicationBuilder builder, string swaggerTitle, string swaggerDescription, Assembly entryAssembly, bool enableCompressionAndCache = false)
    {
        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddSwaggerGen(o =>
        {
            o.SwaggerDoc("v1", new OpenApiInfo { Title = swaggerTitle, Version = "v1", Description = swaggerDescription });
            var xmlPath = Path.Combine(AppContext.BaseDirectory, $"{entryAssembly.GetName().Name}.xml");
            if (File.Exists(xmlPath)) o.IncludeXmlComments(xmlPath);
        });
        builder.Services.AddControllers();
        builder.Services.AddProblemDetails();
        builder.Services.AddCors(o => o.AddPolicy(FrontendCorsPolicy, p =>
            p.WithOrigins(builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? []).AllowAnyHeader().AllowAnyMethod()));

        if (enableCompressionAndCache)
        {
            builder.Services.AddResponseCompression(o =>
            {
                o.EnableForHttps = true;
                o.Providers.Add<BrotliCompressionProvider>();
                o.Providers.Add<GzipCompressionProvider>();
            });
            builder.Services.Configure<BrotliCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
            builder.Services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
            builder.Services.AddOutputCache(o => o.AddPolicy("PublicRead", p => p.Expire(TimeSpan.FromMinutes(5))));
        }
        return builder;
    }

    public static WebApplication UseWhoFightsPipeline(this WebApplication app, bool useCompressionAndCache = false, Action<WebApplication>? onDevelopment = null)
    {
        if (app.Environment.IsDevelopment() || app.Environment.IsStaging())
        {
            app.UseSwagger();
            var color = app.Environment.IsStaging() ? "#f2c744" : "#4caf50";
            var label = app.Environment.EnvironmentName.ToUpperInvariant();
            app.UseSwaggerUI(o => o.HeadContent =
                $"<div style=\"position:fixed;top:0;left:0;right:0;z-index:9999;background:{color};" +
                "color:#000;text-align:center;font-weight:bold;padding:6px;font-family:sans-serif;font-size:13px;\">" +
                $"{label} — internal use only, never shown to real users</div><style>.swagger-ui {{ margin-top: 32px; }}</style>");
        }

        if (app.Environment.IsDevelopment()) onDevelopment?.Invoke(app);
        else { app.UseExceptionHandler(); app.UseHsts(); }

        app.UseHttpsRedirection();
        if (useCompressionAndCache) app.UseResponseCompression();
        app.UseRouting();
        app.UseCors(FrontendCorsPolicy);
        if (useCompressionAndCache) app.UseOutputCache();
        app.UseAuthentication();
        app.UseAuthorization();
        return app;
    }

    public static string GetUserId(this ClaimsPrincipal user) => user.FindFirst(JwtRegisteredClaimNames.Sub)!.Value;
    public static string? GetUserEmail(this ClaimsPrincipal user) => user.FindFirst(JwtRegisteredClaimNames.Email)?.Value;
}
