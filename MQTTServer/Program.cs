using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MQTTnet.AspNetCore;
using MQTTServer.Backend;
using MQTTServer.Services;
using PubSubServer.Client;
using PubSubServer.Redis;
using System;
using System.Diagnostics;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;

var builder = WebApplication.CreateBuilder(args);

bool.TryParse(Environment.GetEnvironmentVariable("USE_UI"), out var useUi);
var uiEnabled = useUi || Debugger.IsAttached;

if (uiEnabled)
{
    builder.Services.AddRazorPages();
    builder.Services.AddServerSideBlazor();
    builder.Services.AddCascadingAuthenticationState();
    builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
        .AddCookie(options =>
        {
            options.LoginPath = "/login";
            options.LogoutPath = "/logout";
            options.AccessDeniedPath = "/login";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Lax;
            // Works both for direct HTTPS and behind a TLS-terminating proxy.
            options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        });
    builder.Services.AddAuthorization();
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    });
}

bool.TryParse(Environment.GetEnvironmentVariable("USE_POSTGRES"), out var usePostgres);

builder.WebHost.UseKestrel(options =>
{
    options.ListenAnyIP(1883, o => o.UseMqtt());
    if (uiEnabled)
    {
        if (builder.Environment.IsProduction())
        {
            options.ListenAnyIP(80);
        }
        if (Debugger.IsAttached)
        {
            options.ListenAnyIP(5001, o => o.UseHttps());
        }
    }
});
builder.Services.AddHostedMqttServer(
    optionsBuilder =>
    {
        optionsBuilder.WithDefaultEndpoint();
        if (bool.TryParse(Environment.GetEnvironmentVariable("USE_CERT"), out var useCert) && useCert)
        {
            optionsBuilder.WithEncryptionCertificate(new CertificateProvider());
            optionsBuilder.WithEncryptedEndpoint();
        }
    });
builder.Services.AddMqttConnectionHandler();
builder.Services.AddConnections();
builder.Services.AddSingleton<_MqttEventHandler>();
builder.Services.AddScoped<MqttEventHandler>();
builder.Services.AddScoped<UserProvider>();
builder.Services.AddScoped<TenantProvider>();
builder.Services.AddScoped<IMqttUserStore, MqttUserStore>();
builder.Services.AddDbContext<MqttDbContext>(options =>
{
    if (usePostgres)
    {
        options.UseNpgsql(Environment.GetEnvironmentVariable("POSTGRES_CONNECTION_STRING"));
    }
    else
    {
        options.UseInMemoryDatabase("mqtt");
    }
});

if (bool.TryParse(Environment.GetEnvironmentVariable("USE_REDIS"), out var useRedis) && useRedis)
{
    builder.Services.AddRedisServices(options =>
    {
        options.UseIsActive(true);

        var channel = Environment.GetEnvironmentVariable("REDIS_DEFAULT_CHANNEL");
        if (!string.IsNullOrWhiteSpace(channel))
        {
            options.UseDefaultChannel(channel);
        }

        var redisConnectionString = Environment.GetEnvironmentVariable("REDIS_CONNECTION_STRING");
        options.UseConnectionString(redisConnectionString);
    });
    builder.Services.AddPubSubClient();

    if (bool.TryParse(Environment.GetEnvironmentVariable("USE_REDIS_QUEUE"), out var useRedisQueue) && useRedisQueue)
    {
        builder.Services.AddQueueClient();
    }
}
builder.Services.AddHostedService<RedisAckBackgroundService>();

var app = builder.Build();

var startupLogger = app.Services.GetRequiredService<ILogger<Program>>();

if (usePostgres)
{
    using (var scope = app.Services.CreateScope())
    using (var dbContext = scope.ServiceProvider.GetRequiredService<MqttDbContext>())
    {
        try
        {
            dbContext.Database.Migrate();
        }
        catch (Exception ex)
        {
            startupLogger.LogCritical(ex, "Database migration failed. Shutting down.");
            throw;
        }
    }
}

app.UseStaticFiles();
var eventHandler = app.Services.GetRequiredService<_MqttEventHandler>();

if (uiEnabled)
{
    app.UseForwardedHeaders();
    app.UseHttpsRedirection();
}

app.UseRouting();

if (uiEnabled)
{
    var adminUser = Environment.GetEnvironmentVariable("ADMIN_USERNAME");
    var adminPass = Environment.GetEnvironmentVariable("ADMIN_PASSWORD");
    if (string.IsNullOrEmpty(adminUser) || string.IsNullOrEmpty(adminPass))
    {
        startupLogger.LogWarning("USE_UI is enabled but ADMIN_USERNAME/ADMIN_PASSWORD are not set. The admin UI will reject all logins until they are configured.");
    }

    app.UseAuthentication();
    app.UseAuthorization();

    app.MapGet("/login", (HttpContext ctx) =>
    {
        var error = ctx.Request.Query.ContainsKey("error")
            ? "<p style=\"color:#c00\">Invalid credentials.</p>"
            : string.Empty;
        var html = $@"<!DOCTYPE html><html><head><meta charset=""utf-8""><title>Sign in</title></head>
<body style=""font-family:sans-serif;max-width:320px;margin:80px auto"">
<h2>MQTT Server</h2>{error}
<form method=""post"" action=""/login"">
<p><input name=""username"" placeholder=""Username"" autofocus style=""width:100%;padding:8px""></p>
<p><input name=""password"" type=""password"" placeholder=""Password"" style=""width:100%;padding:8px""></p>
<p><button type=""submit"" style=""width:100%;padding:8px"">Sign in</button></p>
</form></body></html>";
        return Results.Content(html, "text/html");
    });

    app.MapPost("/login", async (HttpContext ctx) =>
    {
        var form = await ctx.Request.ReadFormAsync();
        var username = form["username"].ToString();
        var password = form["password"].ToString();

        if (!string.IsNullOrEmpty(adminUser)
            && !string.IsNullOrEmpty(adminPass)
            && FixedTimeEquals(username, adminUser)
            && FixedTimeEquals(password, adminPass))
        {
            var claims = new[] { new Claim(ClaimTypes.Name, username) };
            var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
            await ctx.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
            return Results.Redirect("/");
        }

        return Results.Redirect("/login?error=1");
    });

    app.MapGet("/logout", async (HttpContext ctx) =>
    {
        await ctx.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return Results.Redirect("/login");
    });

    app.MapBlazorHub();
    app.MapFallbackToPage("/_Host").RequireAuthorization();
}

app.UseMqttServer(
    server =>
    {
        server.ValidatingConnectionAsync += eventHandler.ValidateConnectionAsync;
        server.ClientConnectedAsync += eventHandler.OnClientConnectedAsync;
        server.ClientDisconnectedAsync += eventHandler.OnClientDisconnectedAsync;
        server.ClientAcknowledgedPublishPacketAsync += eventHandler.OnClientAcknowledgedPublishPacketAsync;
        server.InterceptingPublishAsync += eventHandler.OnInterceptingPublishAsync;
        server.LoadingRetainedMessageAsync += eventHandler.OnLoadingRetainedMessageAsync;
        server.RetainedMessageChangedAsync += eventHandler.OnRetainedMessageChangedAsync;
        server.RetainedMessagesClearedAsync += eventHandler.OnRetainedMessagesClearedAsync;
        server.ClientSubscribedTopicAsync += eventHandler.OnClientSubscribedTopicAsync;
        server.ClientUnsubscribedTopicAsync += eventHandler.OnClientUnsubscribedTopicAsync;
        server.InterceptingSubscriptionAsync += eventHandler.OnInterceptingSubscriptionAsync;
    });

app.Run();

static bool FixedTimeEquals(string a, string b)
{
    var ba = Encoding.UTF8.GetBytes(a ?? string.Empty);
    var bb = Encoding.UTF8.GetBytes(b ?? string.Empty);
    return CryptographicOperations.FixedTimeEquals(ba, bb);
}
