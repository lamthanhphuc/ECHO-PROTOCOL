using System.Text;
using System.Text.Json.Serialization;
using System.Security.Claims;
using EchoProtocol.Api.Common;
using EchoProtocol.Api.Configurations;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.Enums;
using EchoProtocol.Api.Health;
using EchoProtocol.Api.Data.Telemetry;
using EchoProtocol.Api.Services;
using EchoProtocol.Api.Services.Interfaces;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using MongoDB.Driver;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    });

builder.Services.Configure<ApiBehaviorOptions>(options =>
{
    options.InvalidModelStateResponseFactory = context =>
    {
        var response = ApiResponse<object>.Fail("Validation failed", ErrorCodes.ValidationError);
        return new BadRequestObjectResult(response);
    };
});

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "ECHO PROTOCOL API",
        Version = "v1",
        Description = "Backend API for ECHO PROTOCOL"
    });

    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Enter JWT token (raw token only; Swagger adds 'Bearer' prefix)"
    });

    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference
                {
                    Type = ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
            },
            Array.Empty<string>()
        }
    });
});

builder.Services.Configure<JwtSettings>(
    builder.Configuration.GetSection(JwtSettings.SectionName));
builder.Services.Configure<AdminSeedSettings>(
    builder.Configuration.GetSection(AdminSeedSettings.SectionName));
builder.Services.Configure<MongoDbSettings>(
    builder.Configuration.GetSection(MongoDbSettings.SectionName));
builder.Services.AddOptions<MatchAuthoritySettings>()
    .Configure(settings => settings.EnableRemoteFixed = builder.Environment.IsProduction())
    .Bind(builder.Configuration.GetSection(MatchAuthoritySettings.SectionName));
builder.Services.Configure<PlayerAIProfileSettings>(
    builder.Configuration.GetSection(PlayerAIProfileSettings.SectionName));
builder.Services.Configure<TeamProfileSettings>(
    builder.Configuration.GetSection(TeamProfileSettings.SectionName));
builder.Services.AddOptions<AEDPreMatchPolicySettings>()
    .Bind(builder.Configuration.GetSection(
        AEDPreMatchPolicySettings.SectionName))
    .Validate(x => x.IsContractValid(),
        "AED pre-match policy configuration is invalid")
    .ValidateOnStart();
builder.Services.AddOptions<LoadoutSettings>()
    .Bind(builder.Configuration.GetSection(LoadoutSettings.SectionName))
    .Validate(settings => settings.TeamToolSlotCount == 1,
        "Loadout:TeamToolSlotCount must be exactly 1 for the current gameplay contract")
    .ValidateOnStart();
builder.Services.Configure<PaymentCatalogSettings>(
    builder.Configuration.GetSection(PaymentCatalogSettings.SectionName));
builder.Services.Configure<PayOSSettings>(settings =>
{
    settings.ClientId = builder.Configuration["PAYOS_CLIENT_ID"] ?? string.Empty;
    settings.ApiKey = builder.Configuration["PAYOS_API_KEY"] ?? string.Empty;
    settings.ChecksumKey = builder.Configuration["PAYOS_CHECKSUM_KEY"] ?? string.Empty;
    settings.BaseUrl = builder.Configuration["PAYOS_BASE_URL"] ?? "https://api-merchant.payos.vn";
    settings.ReturnUrl = builder.Configuration["PAYOS_RETURN_URL"] ?? string.Empty;
    settings.CancelUrl = builder.Configuration["PAYOS_CANCEL_URL"] ?? string.Empty;
});

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseNpgsql(connectionString));

var mongoConnectionString = builder.Configuration.GetConnectionString("MongoDb")
    ?? throw new InvalidOperationException("Connection string 'MongoDb' not found.");
var mongoDbSettings = builder.Configuration
    .GetSection(MongoDbSettings.SectionName)
    .Get<MongoDbSettings>()
    ?? throw new InvalidOperationException("MongoDB settings not configured.");

ValidateMongoDbSettings(mongoDbSettings);

builder.Services.AddSingleton<IMongoClient>(_ =>
{
    var settings = MongoClientSettings.FromConnectionString(mongoConnectionString);
    settings.ServerSelectionTimeout = TimeSpan.FromSeconds(5);
    return new MongoClient(settings);
});
builder.Services.AddSingleton(sp =>
    sp.GetRequiredService<IMongoClient>().GetDatabase(mongoDbSettings.DatabaseName));
builder.Services.AddSingleton<ITelemetryEventRepository, MongoTelemetryEventRepository>();

builder.Services.AddHealthChecks()
    .AddCheck<DatabaseHealthCheck>("postgresql", tags: ["dependency", "readiness"])
    .AddCheck<MongoDatabaseHealthCheck>("mongodb", tags: ["dependency", "readiness"])
    .AddCheck<SchemaHealthCheck>("schema", tags: ["readiness"], timeout: TimeSpan.FromSeconds(5));

var jwtSettings = builder.Configuration
    .GetSection(JwtSettings.SectionName)
    .Get<JwtSettings>()
    ?? throw new InvalidOperationException("JWT settings not configured.");

ValidateJwtSettings(jwtSettings);

var matchAuthoritySettings = builder.Configuration
    .GetSection(MatchAuthoritySettings.SectionName)
    .Get<MatchAuthoritySettings>()
    ?? throw new InvalidOperationException("Match authority settings not configured.");
ValidateMatchAuthoritySettings(matchAuthoritySettings);
if (builder.Environment.IsProduction() && !matchAuthoritySettings.HasValidDemoPolicy())
    throw new InvalidOperationException("Production demo rewards require an expiry or explicit Always mode.");

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwtSettings.Issuer,
            ValidAudience = jwtSettings.Audience,
            IssuerSigningKey = new SymmetricSecurityKey(
                Encoding.UTF8.GetBytes(jwtSettings.SecretKey)),
            ClockSkew = TimeSpan.FromSeconds(30)
        };

        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = async context =>
            {
                if (!Guid.TryParse(context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
                {
                    context.Fail("Invalid account");
                    return;
                }
                var db = context.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
                var version = context.Principal?.FindFirstValue(JwtTokenService.AccountVersionClaim);
                var updatedAt = await db.Users.AsNoTracking()
                    .Where(user => user.Id == userId && user.Status == UserStatus.ACTIVE)
                    .Select(user => (DateTime?)user.UpdatedAt)
                    .SingleOrDefaultAsync(context.HttpContext.RequestAborted);
                if (updatedAt is null || version != JwtTokenService.AccountVersion(updatedAt.Value))
                    context.Fail("Account unavailable or session revoked");
            },
            OnChallenge = async context =>
            {
                context.HandleResponse();
                if (context.Response.HasStarted)
                {
                    return;
                }

                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                context.Response.ContentType = "application/json";

                string errorCode;
                string message;

                if (context.AuthenticateFailure is not null)
                {
                    errorCode = ErrorCodes.TokenInvalid;
                    message = "Invalid or expired token";
                }
                else
                {
                    errorCode = ErrorCodes.Unauthorized;
                    message = "Unauthorized";
                }

                await context.Response.WriteAsJsonAsync(
                    ApiResponse<object>.Fail(message, errorCode));
            },
            OnForbidden = async context =>
            {
                if (context.Response.HasStarted)
                {
                    return;
                }

                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsJsonAsync(
                    ApiResponse<object>.Fail("Forbidden", ErrorCodes.Forbidden));
            }
        };
    });

builder.Services.AddAuthorization();

builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddScoped<IPasswordHasher, BCryptPasswordHasher>();
builder.Services.AddScoped<IJwtTokenService, JwtTokenService>();
builder.Services.AddScoped<ITelemetryService, TelemetryService>();
builder.Services.AddScoped<MatchAuthorityService>();
builder.Services.AddScoped<IMatchAuthorityService>(services => services.GetRequiredService<MatchAuthorityService>());
builder.Services.AddScoped<MatchResultService>();
builder.Services.AddScoped<IMatchResultService>(services => services.GetRequiredService<MatchResultService>());
builder.Services.AddScoped<ILeaderboardService, LeaderboardService>();
builder.Services.AddScoped<IRewardService, RewardService>();
builder.Services.AddSingleton<IRewardPolicy, RewardPolicyV1>();
builder.Services.AddScoped<IPlayerProfileService, PlayerProfileService>();
builder.Services.AddScoped<IProgressionService, ProgressionService>();
builder.Services.AddSingleton<IProgressionPolicy, ProgressionPolicyV1>();
builder.Services.AddScoped<IShopCatalogService, ShopCatalogService>();
builder.Services.AddScoped<IPurchaseService, PurchaseService>();
builder.Services.AddScoped<IInventoryService, InventoryService>();
builder.Services.AddScoped<ILoadoutService, LoadoutService>();
builder.Services.AddScoped<IAdminQueryService, AdminQueryService>();
builder.Services.AddScoped<RemoteFixedBalanceAdminService>();
builder.Services.AddScoped<AdaptiveConfigurationService>();
builder.Services.AddScoped<ProfileTuningService>();
builder.Services.AddScoped<EconomyAdminService>();
builder.Services.AddScoped<EventGiftService>();
builder.Services.AddScoped<GameAnnouncementService>();
builder.Services.AddMemoryCache();
builder.Services.AddScoped<AdaptiveMatchAuditService>();
builder.Services.AddScoped<AdminBalanceAnalyticsService>();
builder.Services.AddScoped<AdminModerationService>();
builder.Services.AddScoped<AdminDashboardService>();
builder.Services.AddScoped<RoomSessionService>();
builder.Services.AddHostedService<RoomLeaseCleanupWorker>();
builder.Services.AddScoped<IMatchTelemetryAggregator, MatchTelemetryAggregator>();
builder.Services.AddScoped<IPlayerAIProfileUpdater, PlayerAIProfileUpdater>();
builder.Services.AddSingleton<IPlayerAIProfilePolicy, ConfiguredPlayerAIProfilePolicy>();
builder.Services.AddScoped<ITeamProfileService, TeamProfileService>();
builder.Services.AddSingleton<ITeamProfilePolicy, ConfiguredTeamProfilePolicy>();
builder.Services.AddScoped<IScenarioConfigRegistry, ScenarioConfigRegistry>();
builder.Services.AddScoped<IAIProfileReadService, AIProfileReadService>();
builder.Services.AddScoped<IAdaptiveInputSnapshotBuilder, AdaptiveInputSnapshotBuilder>();
builder.Services.AddScoped<IScenarioService, ScenarioService>();
builder.Services.AddScoped<IScenarioSnapshotReadService, ScenarioSnapshotReadService>();
builder.Services.AddScoped<IScenarioAdaptivePlanV2Service, ScenarioAdaptivePlanV2Service>();
builder.Services.Configure<AEDV02PilotSettings>(builder.Configuration.GetSection("AEDV02Pilot"));
builder.Services.AddScoped<AEDV02SourceVerifier>();
builder.Services.AddScoped<AEDV02DecisionService>();
builder.Services.AddScoped<IAEDv2PhaseEvidenceVerifier, AEDv2PhaseEvidenceVerifier>();
builder.Services.AddScoped<IAEDDirectorApprovalV1Service, AEDDirectorApprovalV1Service>();
builder.Services.AddScoped<IMatchProfilePostProcessingService, MatchProfilePostProcessingService>();
builder.Services.AddHostedService<MatchProfilePostProcessingWorker>();
builder.Services.AddScoped<IPaymentOrderService, PaymentOrderService>();
builder.Services.AddSingleton<IPaymentCatalogService, PaymentCatalogService>();
builder.Services.AddHttpClient<PayOSPaymentProvider>();
builder.Services.AddScoped<IPaymentProvider>(services =>
    services.GetRequiredService<PayOSPaymentProvider>());
builder.Services.AddScoped<IPaymentProviderRegistry, PaymentProviderRegistry>();
builder.Services.AddScoped<IPaymentCheckoutService, PaymentCheckoutService>();
builder.Services.AddScoped<IPaymentFulfillmentService, PaymentFulfillmentService>();
builder.Services.AddScoped<PaymentRecoveryService>();
builder.Services.AddHostedService<PaymentFulfillmentRecoveryWorker>();
builder.Services.AddScoped<PaymentOrderReconciliationService>();
builder.Services.AddHostedService<PaymentOrderReconciliationWorker>();
builder.Services.AddScoped<IPaymentWebhookService, PaymentWebhookService>();
builder.Services.AddSingleton<IMatchJoinProofService, MatchJoinProofService>();
builder.Services.AddSingleton(TimeProvider.System);

builder.Services.AddCors(options =>
{
    options.AddPolicy("EchoProtocolDev", policy =>
    {
        policy.WithOrigins(
                "http://localhost",
                "http://127.0.0.1")
            .AllowAnyHeader()
            .AllowAnyMethod();
    });
});

var app = builder.Build();
if (app.Environment.IsProduction())
    app.Logger.LogInformation("Demo reward policy enabled={Enabled}, without expiry={Unlimited}, deadline UTC={Deadline}",
        matchAuthoritySettings.AllowRewardedDemos, matchAuthoritySettings.RewardedDemosWithoutExpiry,
        matchAuthoritySettings.RewardedDemosUntilUtc?.UtcDateTime);

if (args is ["migrate-release"])
{
    await using var scope = app.Services.CreateAsyncScope();
    await RemoteFixedLifecycleSchema.MigrateReleaseAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    return;
}

try
{
    await MongoTelemetryInitializer.InitializeAsync(
        app.Services.GetRequiredService<ITelemetryEventRepository>());
}
catch (MongoException ex)
{
    app.Logger.LogWarning(
        ex,
        "MongoDB telemetry initialization failed; Auth and PostgreSQL endpoints remain available.");
}
catch (TimeoutException ex)
{
    app.Logger.LogWarning(
        ex,
        "MongoDB telemetry initialization timed out; Auth and PostgreSQL endpoints remain available.");
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();

    using var scope = app.Services.CreateScope();
    var startupLogger = scope.ServiceProvider
        .GetRequiredService<ILoggerFactory>()
        .CreateLogger("Startup");

    try
    {
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.MigrateAsync();
        await DbInitializer.InitializeAsync(
            db,
            scope.ServiceProvider.GetRequiredService<IOptions<AdminSeedSettings>>(),
            scope.ServiceProvider.GetRequiredService<IPasswordHasher>(),
            scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("DbInitializer"));

        await ShopCatalogSeeder.SeedTestCatalogAsync(
            db,
            scope.ServiceProvider.GetRequiredService<TimeProvider>(),
            scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("ShopCatalogSeeder"));
    }
    catch (Exception ex)
    {
        startupLogger.LogError(ex, "Development database migration or seed failed.");
        throw;
    }
}

if (app.Environment.IsProduction())
{
    var migrateOnStartup =
        app.Configuration.GetValue<bool>("Database:MigrateOnStartup");

    var seedAdmin =
        app.Configuration.GetValue<bool>("AdminSeed:Enabled");

    await using var schemaScope = app.Services.CreateAsyncScope();
    var db = schemaScope.ServiceProvider.GetRequiredService<AppDbContext>();
    var adminSettings = schemaScope.ServiceProvider.GetRequiredService<IOptions<AdminSeedSettings>>();
    if (seedAdmin && (string.IsNullOrWhiteSpace(adminSettings.Value.Username) ||
                      string.IsNullOrWhiteSpace(adminSettings.Value.Password)))
        throw new InvalidOperationException("Production admin bootstrap requires username and password.");

    if (migrateOnStartup) await RemoteFixedLifecycleSchema.MigrateReleaseAsync(db);
    else await RemoteFixedLifecycleSchema.RequireReadyAsync(db);

    if (seedAdmin)
        await DbInitializer.InitializeAsync(db, adminSettings,
            schemaScope.ServiceProvider.GetRequiredService<IPasswordHasher>(),
            schemaScope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("DbInitializer"));
}
if (app.Environment.IsProduction() || app.Services.GetRequiredService<IOptions<AEDV02PilotSettings>>().Value.Enabled)
{
    using var registryScope = app.Services.CreateScope();
    await AEDV02SceneRegistry.RegisterPilotAsync(registryScope.ServiceProvider.GetRequiredService<AppDbContext>(),
        await File.ReadAllTextAsync(Path.Combine(app.Environment.ContentRootPath, "Content/AEDV02/Rev02SceneManifest.json")),
        registryScope.ServiceProvider.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime);
}
if (app.Environment.IsProduction())
{
    using var shopScope =
        app.Services.CreateScope();

    var shopDb =
        shopScope.ServiceProvider
            .GetRequiredService<AppDbContext>();

    await ShopCatalogSeeder
        .SeedProductionCatalogAsync(
            shopDb,
            shopScope.ServiceProvider
                .GetRequiredService<TimeProvider>(),
            shopScope.ServiceProvider
                .GetRequiredService<ILoggerFactory>()
                .CreateLogger("ShopCatalogSeeder"));
    await shopScope.ServiceProvider.GetRequiredService<ProfileTuningService>()
        .EnsureReleaseBaselineAsync(app.Lifetime.ApplicationStopping);
}
app.UseHttpsRedirection();
app.UseCors("EchoProtocolDev");
app.UseAuthentication();
app.UseAuthorization();
app.UseMiddleware<EchoProtocol.Api.Legal.AgreementGateMiddleware>();
app.MapControllers();

app.Run();

static void ValidateJwtSettings(JwtSettings settings)
{
    if (string.IsNullOrWhiteSpace(settings.SecretKey))
    {
        throw new InvalidOperationException("JWT SecretKey is not configured.");
    }

    if (Encoding.UTF8.GetBytes(settings.SecretKey).Length < 32)
    {
        throw new InvalidOperationException(
            "JWT SecretKey must be at least 32 bytes when UTF-8 encoded.");
    }

    if (string.IsNullOrWhiteSpace(settings.Issuer))
    {
        throw new InvalidOperationException("JWT Issuer is not configured.");
    }

    if (string.IsNullOrWhiteSpace(settings.Audience))
    {
        throw new InvalidOperationException("JWT Audience is not configured.");
    }

    if (settings.ExpiryMinutes <= 0)
    {
        throw new InvalidOperationException("JWT ExpiryMinutes must be greater than zero.");
    }

    if (settings.RefreshTokenExpiryDays is < 1 or > 90)
    {
        throw new InvalidOperationException(
            "JWT RefreshTokenExpiryDays must be between 1 and 90.");
    }
}

static void ValidateMongoDbSettings(MongoDbSettings settings)
{
    if (string.IsNullOrWhiteSpace(settings.DatabaseName))
    {
        throw new InvalidOperationException("MongoDb:DatabaseName is not configured.");
    }

    if (string.IsNullOrWhiteSpace(settings.TelemetryCollectionName))
    {
        throw new InvalidOperationException("MongoDb:TelemetryCollectionName is not configured.");
    }

    if (settings.MaxBatchSize is < 1 or > 5000)
    {
        throw new InvalidOperationException("MongoDb:MaxBatchSize must be between 1 and 5000.");
    }

    if (string.IsNullOrWhiteSpace(settings.SupportedSchemaVersion))
    {
        throw new InvalidOperationException("MongoDb:SupportedSchemaVersion is not configured.");
    }

    if (settings.MaxValueJsonBytes is < 256 or > 1_048_576)
    {
        throw new InvalidOperationException("MongoDb:MaxValueJsonBytes must be between 256 and 1048576.");
    }

    if (settings.MaxFutureSkewMinutes is < 0 or > 60)
    {
        throw new InvalidOperationException("MongoDb:MaxFutureSkewMinutes must be between 0 and 60.");
    }

    if (settings.MaxEventAgeDays is < 1 or > 365)
    {
        throw new InvalidOperationException("MongoDb:MaxEventAgeDays must be between 1 and 365.");
    }
}

static void ValidateMatchAuthoritySettings(MatchAuthoritySettings settings)
{
    if (Encoding.UTF8.GetByteCount(settings.ProofSigningKey) < 32)
    {
        throw new InvalidOperationException(
            "MatchAuthority ProofSigningKey must be at least 32 bytes when UTF-8 encoded.");
    }

    if (settings.JoinProofLifetimeSeconds is < 30 or > 600)
    {
        throw new InvalidOperationException(
            "MatchAuthority JoinProofLifetimeSeconds must be between 30 and 600.");
    }

    if (settings.LeaseLifetimeSeconds is < 15 or > 300)
    {
        throw new InvalidOperationException(
            "MatchAuthority LeaseLifetimeSeconds must be between 15 and 300.");
    }

    if (settings.TelemetryDelegationRetentionHours is < 1 or > 168)
    {
        throw new InvalidOperationException(
            "MatchAuthority TelemetryDelegationRetentionHours must be between 1 and 168.");
    }
}
