using Application.Modules.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Text.Json.Serialization;
using Application.Modules.HomeAssistant;
using Application.Modules.Wardrobe;
using Persistance;
using Application.Modules.Finance;
using SweetHomeApi.Infrastructure.Auth;
using SweetHomeApi.Infrastructure.Finance;
using SweetHomeApi.Infrastructure.Flatlay;
using SweetHomeApi.Infrastructure.HomeAssistant;
using SweetHomeApi.Infrastructure.Monitoring;
using SweetHomeApi.Infrastructure.Realtime;
using SweetHomeApi.Registration;

var importDataProtectionKeys = args is ["--import-data-protection-keys"];
var builder = WebApplication.CreateBuilder(importDataProtectionKeys ? [] : args);
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);
builder.Configuration.AddEnvironmentVariables();

builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    });

builder.Services.RegisterRepositories();
builder.Services.RegisterApplicationServices();
builder.Services.AddSingleton<IHomeRealtimeBroadcaster, HomeRealtimeBroadcaster>();
builder.Services.Configure<HomeAssistantOptions>(builder.Configuration.GetSection("HomeAssistant"));
builder.Services.AddSingleton<IHomeAccess, HomeAccess>();
builder.Services.AddSingleton<HomeStateCache>();
builder.Services.AddSingleton<IHomeStateCache>(services => services.GetRequiredService<HomeStateCache>());
builder.Services.AddHostedService<HomeAssistantWebSocketWorker>();
builder.Services.AddScoped<SweetHomeApi.Controllers.SmartHome.HomeEventWriter>();
builder.Services.AddHttpClient<IHomeAssistantClient, HomeAssistantClient>()
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate
    });
builder.Services.Configure<FlatlayOptions>(builder.Configuration.GetSection("Flatlay"));
builder.Services.AddHttpClient<IFlatlayClient, FlatlayClient>(client => client.Timeout = Timeout.InfiniteTimeSpan);
builder.Services.AddSingleton<WardrobeImageQueue>();
builder.Services.AddSingleton<IWardrobeImageQueue>(sp => sp.GetRequiredService<WardrobeImageQueue>());
builder.Services.AddHostedService<WardrobeImageProcessingWorker>();
builder.Services.Configure<ReceiptRecognitionOptions>(builder.Configuration.GetSection("Finance:Recognition"));
builder.Services.Configure<AnthropicRecognitionOptions>(builder.Configuration.GetSection("Finance:Recognition:Anthropic"));
// Два провайдера под одним интерфейсом: воркер берёт все и выстраивает по Finance:Recognition:Order.
// Имена клиентов разные, иначе прокси Anthropic достался бы и Yandex.
builder.Services.AddHttpClient<IReceiptRecognizer, OpenAiCompatibleReceiptRecognizer>("finance-openai",
    client => client.Timeout = Timeout.InfiniteTimeSpan);
builder.Services.AddHttpClient<IReceiptRecognizer, AnthropicReceiptRecognizer>("finance-anthropic",
        client => client.Timeout = Timeout.InfiniteTimeSpan)
    .ConfigurePrimaryHttpMessageHandler(sp =>
    {
        var settings = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<AnthropicRecognitionOptions>>().Value;
        // Anthropic не обслуживает запросы из России — с российского сервера ходим через прокси.
        return AnthropicRecognitionOptions.TryCreateProxy(settings.ProxyUrl, out var proxy)
            ? new SocketsHttpHandler { Proxy = proxy, UseProxy = true }
            : new SocketsHttpHandler();
    });
builder.Services.AddSingleton<FinanceRecognitionQueue>();
builder.Services.AddSingleton<IFinanceRecognitionQueue>(sp => sp.GetRequiredService<FinanceRecognitionQueue>());
builder.Services.AddHostedService<FinanceRecognitionWorker>();

// Добавляем сервисы Swagger
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowSpecificOrigin",
        policy =>
        {
            policy.SetIsOriginAllowed(origin =>
                    Uri.TryCreate(origin, UriKind.Absolute, out var uri) && IsTrustedFrontend(uri))
                .AllowAnyHeader()
                .AllowAnyMethod()
                .AllowCredentials();
        });
});


var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
builder.Services.AddDbContext<SweetHomeDbContext>(options =>
    options.UseNpgsql(connectionString)
        .ConfigureWarnings(warnings => warnings.Ignore(RelationalEventId.PendingModelChangesWarning))
);

builder.Services.AddDataProtection()
    .PersistKeysToDbContext<SweetHomeDbContext>();

builder.Services.AddIdentity<ApplicationUser, IdentityRole>()
    .AddEntityFrameworkStores<SweetHomeDbContext>()
    .AddDefaultTokenProviders();

builder.Services.ConfigureApplicationCookie(options =>
{
    var authCookieLifetime = TimeSpan.FromDays(365 * 50);

    options.Cookie.HttpOnly = true;
    options.Cookie.IsEssential = true;
    options.Cookie.SameSite = SameSiteMode.None;
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    options.Cookie.MaxAge = authCookieLifetime;
    options.ExpireTimeSpan = authCookieLifetime;
    options.SlidingExpiration = true;

    options.Events.OnRedirectToLogin = context =>
    {
        // Возвращаем 401 (Unauthorized) вместо перенаправления
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return Task.CompletedTask;
    };

    options.Events.OnRedirectToAccessDenied = context =>
    {
        // Возвращаем 403 (Forbidden) вместо перенаправления
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return Task.CompletedTask;
    };
});



var app = builder.Build();
app.UseHttpsRedirection();
app.UseRouting();
app.UseCors("AllowSpecificOrigin");
app.UseMiddleware<ApiFailureMiddleware>();

// Swagger только в Development или при явном Swagger__Enabled=true
if (app.Environment.IsDevelopment() || app.Configuration.GetValue<bool>("Swagger:Enabled"))
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseAuthentication();
app.UseAuthorization();
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(25) });

app.MapControllers();
app.MapGet("/ws/home", async (
    HttpContext context,
    UserManager<ApplicationUser> userManager,
    IHomeRealtimeBroadcaster realtimeBroadcaster,
    CancellationToken cancellationToken) =>
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }

    // Browser WebSocket upgrades do not enforce the HTTP CORS policy.
    var origin = context.Request.Headers.Origin.ToString();
    if (origin.Length > 0 && (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) ||
        uri.Scheme is not ("http" or "https") ||
        (!IsTrustedFrontend(uri) && !string.Equals(uri.Authority, context.Request.Host.Value, StringComparison.OrdinalIgnoreCase))))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }

    var userId = userManager.GetUserId(context.User);
    if (string.IsNullOrWhiteSpace(userId))
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }

    using var webSocket = await context.WebSockets.AcceptWebSocketAsync();
    await realtimeBroadcaster.AddClientAsync(userId, webSocket, cancellationToken);
}).RequireAuthorization();

using (var scope = app.Services.CreateScope())
{
    var services = scope.ServiceProvider;
    var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("DatabaseMigration");

    try
    {
        var context = services.GetRequiredService<SweetHomeDbContext>();
        context.Database.Migrate();
        if (importDataProtectionKeys)
        {
            var imported = LegacyDataProtectionKeys.Import(context, Console.OpenStandardInput());
            logger.LogInformation("Imported {Count} Data Protection keys and revocations.", imported);
            return;
        }

        ApplySmartHomeSchemaGuard(context);
        ApplyMoviesSchemaGuard(context);
        ApplyWardrobeSchemaGuard(context);
        ApplyFinanceSchemaGuard(context);
    }
    catch (Exception ex)
    {
        logger.LogCritical(ex, "Failed to initialize the database.");
        throw;
    }
}


app.Run();

static bool IsTrustedFrontend(Uri origin) => origin.IsLoopback || origin.Host == "176.123.163.67";

static void ApplySmartHomeSchemaGuard(SweetHomeDbContext context)
{
    context.Database.ExecuteSqlRaw("""
        CREATE TABLE IF NOT EXISTS "SmartHomeScenarios" (
            "Id" text NOT NULL,
            "Name" text NOT NULL,
            "Icon" text NOT NULL,
            "ActionsJson" text NOT NULL,
            "CreatedAt" timestamp with time zone NOT NULL,
            "UpdatedAt" timestamp with time zone NOT NULL,
            "UserId" text NOT NULL,
            CONSTRAINT "PK_SmartHomeScenarios" PRIMARY KEY ("Id"),
            CONSTRAINT "FK_SmartHomeScenarios_AspNetUsers_UserId" FOREIGN KEY ("UserId") REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE
        );

        CREATE INDEX IF NOT EXISTS "IX_SmartHomeScenarios_UserId"
            ON "SmartHomeScenarios" ("UserId");

        CREATE TABLE IF NOT EXISTS "SmartHomeAutomations" (
            "Id" text NOT NULL,
            "Name" text NOT NULL,
            "Enabled" boolean NOT NULL,
            "TriggerJson" text NOT NULL,
            "ConditionsJson" text NOT NULL,
            "ActionsJson" text NOT NULL,
            "CreatedAt" timestamp with time zone NOT NULL,
            "UpdatedAt" timestamp with time zone NOT NULL,
            "LastExecutedAt" timestamp with time zone NULL,
            "UserId" text NOT NULL,
            CONSTRAINT "PK_SmartHomeAutomations" PRIMARY KEY ("Id"),
            CONSTRAINT "FK_SmartHomeAutomations_AspNetUsers_UserId" FOREIGN KEY ("UserId") REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE
        );

        CREATE INDEX IF NOT EXISTS "IX_SmartHomeAutomations_UserId"
            ON "SmartHomeAutomations" ("UserId");

        CREATE TABLE IF NOT EXISTS "SmartHomeEvents" (
            "Id" text NOT NULL,
            "Type" text NOT NULL,
            "Title" text NOT NULL,
            "Message" text NOT NULL,
            "EntityId" text NULL,
            "RoomId" text NULL,
            "PayloadJson" text NOT NULL,
            "CreatedAt" timestamp with time zone NOT NULL,
            "UserId" text NOT NULL,
            CONSTRAINT "PK_SmartHomeEvents" PRIMARY KEY ("Id"),
            CONSTRAINT "FK_SmartHomeEvents_AspNetUsers_UserId" FOREIGN KEY ("UserId") REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE
        );

        CREATE INDEX IF NOT EXISTS "IX_SmartHomeEvents_CreatedAt"
            ON "SmartHomeEvents" ("CreatedAt");

        CREATE INDEX IF NOT EXISTS "IX_SmartHomeEvents_UserId"
            ON "SmartHomeEvents" ("UserId");
        """);
}

static void ApplyMoviesSchemaGuard(SweetHomeDbContext context)
{
    context.Database.ExecuteSqlRaw("""
        CREATE TABLE IF NOT EXISTS "Movies" (
            "MovieId" text NOT NULL,
            "Title" text NOT NULL,
            "ContentType" text NOT NULL,
            "Rating" numeric NULL,
            "Genres" text[] NOT NULL,
            "Country" text NULL,
            "Comment" text NULL,
            "CreatedAt" timestamp with time zone NOT NULL,
            "UpdatedAt" timestamp with time zone NOT NULL,
            "UserId" text NOT NULL,
            CONSTRAINT "PK_Movies" PRIMARY KEY ("MovieId"),
            CONSTRAINT "FK_Movies_AspNetUsers_UserId" FOREIGN KEY ("UserId") REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE
        );

        CREATE INDEX IF NOT EXISTS "IX_Movies_CreatedAt"
            ON "Movies" ("CreatedAt");

        CREATE INDEX IF NOT EXISTS "IX_Movies_Rating"
            ON "Movies" ("Rating");

        CREATE INDEX IF NOT EXISTS "IX_Movies_Title"
            ON "Movies" ("Title");

        CREATE INDEX IF NOT EXISTS "IX_Movies_UpdatedAt"
            ON "Movies" ("UpdatedAt");

        CREATE INDEX IF NOT EXISTS "IX_Movies_UserId"
            ON "Movies" ("UserId");

        ALTER TABLE "Movies"
            ADD COLUMN IF NOT EXISTS "ImportedFromMovieId" text NULL;

        CREATE INDEX IF NOT EXISTS "IX_Movies_UserId_ImportedFromMovieId"
            ON "Movies" ("UserId", "ImportedFromMovieId");

        CREATE TABLE IF NOT EXISTS "MovieShareSettings" (
            "UserId" text NOT NULL,
            "ShareMovies" boolean NOT NULL,
            CONSTRAINT "PK_MovieShareSettings" PRIMARY KEY ("UserId"),
            CONSTRAINT "FK_MovieShareSettings_AspNetUsers_UserId" FOREIGN KEY ("UserId") REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE
        );
        """);
}

static void ApplyWardrobeSchemaGuard(SweetHomeDbContext context)
{
    // Страховка на случай, если миграция AddWardrobe не была применена (по аналогии с Movies).
    context.Database.ExecuteSqlRaw("""
        CREATE TABLE IF NOT EXISTS "WardrobeItems" (
            "Id" text NOT NULL,
            "Name" character varying(120) NOT NULL,
            "Category" text NOT NULL,
            "Colors" text[] NOT NULL,
            "Seasons" text[] NOT NULL,
            "Styles" text[] NOT NULL,
            "Warmth" integer NOT NULL,
            "Brand" character varying(80) NULL,
            "Notes" character varying(1000) NULL,
            "IsFavorite" boolean NOT NULL,
            "HasImage" boolean NOT NULL,
            "ImageUpdatedAt" timestamp with time zone NULL,
            "WearCount" integer NOT NULL,
            "LastWornAt" timestamp with time zone NULL,
            "CreatedAt" timestamp with time zone NOT NULL,
            "UpdatedAt" timestamp with time zone NOT NULL,
            "UserId" text NOT NULL,
            CONSTRAINT "PK_WardrobeItems" PRIMARY KEY ("Id"),
            CONSTRAINT "FK_WardrobeItems_AspNetUsers_UserId" FOREIGN KEY ("UserId") REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE
        );

        CREATE INDEX IF NOT EXISTS "IX_WardrobeItems_CreatedAt"
            ON "WardrobeItems" ("CreatedAt");

        CREATE INDEX IF NOT EXISTS "IX_WardrobeItems_UserId"
            ON "WardrobeItems" ("UserId");

        CREATE INDEX IF NOT EXISTS "IX_WardrobeItems_UserId_Category"
            ON "WardrobeItems" ("UserId", "Category");

        CREATE TABLE IF NOT EXISTS "WardrobeItemImages" (
            "ItemId" text NOT NULL,
            "Data" bytea NOT NULL,
            "ContentType" text NOT NULL,
            "UpdatedAt" timestamp with time zone NOT NULL,
            CONSTRAINT "PK_WardrobeItemImages" PRIMARY KEY ("ItemId"),
            CONSTRAINT "FK_WardrobeItemImages_WardrobeItems_ItemId" FOREIGN KEY ("ItemId") REFERENCES "WardrobeItems" ("Id") ON DELETE CASCADE
        );

        CREATE TABLE IF NOT EXISTS "WardrobeOutfits" (
            "Id" text NOT NULL,
            "Name" character varying(80) NOT NULL,
            "ItemIds" text[] NOT NULL,
            "Occasion" text NOT NULL,
            "Temperature" integer NULL,
            "Note" character varying(500) NULL,
            "WearCount" integer NOT NULL,
            "LastWornAt" timestamp with time zone NULL,
            "CreatedAt" timestamp with time zone NOT NULL,
            "UpdatedAt" timestamp with time zone NOT NULL,
            "UserId" text NOT NULL,
            CONSTRAINT "PK_WardrobeOutfits" PRIMARY KEY ("Id"),
            CONSTRAINT "FK_WardrobeOutfits_AspNetUsers_UserId" FOREIGN KEY ("UserId") REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE
        );

        CREATE INDEX IF NOT EXISTS "IX_WardrobeOutfits_CreatedAt"
            ON "WardrobeOutfits" ("CreatedAt");

        CREATE INDEX IF NOT EXISTS "IX_WardrobeOutfits_UserId"
            ON "WardrobeOutfits" ("UserId");

        ALTER TABLE "WardrobeItems"
            ADD COLUMN IF NOT EXISTS "ImageStatus" text NOT NULL DEFAULT 'NONE',
            ADD COLUMN IF NOT EXISTS "ImageVariant" text NOT NULL DEFAULT 'ORIGINAL';

        ALTER TABLE "WardrobeItemImages"
            ADD COLUMN IF NOT EXISTS "ProcessedData" bytea NULL,
            ADD COLUMN IF NOT EXISTS "ProcessedContentType" text NULL,
            ADD COLUMN IF NOT EXISTS "ProcessingStatus" text NOT NULL DEFAULT 'NONE',
            ADD COLUMN IF NOT EXISTS "Revision" integer NOT NULL DEFAULT 0;

        CREATE INDEX IF NOT EXISTS "IX_WardrobeItemImages_ProcessingStatus"
            ON "WardrobeItemImages" ("ProcessingStatus");

        CREATE SEQUENCE IF NOT EXISTS "WardrobeImageRevisionSeq" AS integer CYCLE;
        """);
}

static void ApplyFinanceSchemaGuard(SweetHomeDbContext context)
{
    // Страховка на случай, если миграция AddFinance не была применена (по аналогии с Wardrobe).
    context.Database.ExecuteSqlRaw("""
        CREATE TABLE IF NOT EXISTS "FinanceReceipts" (
            "Id" text NOT NULL,
            "Source" text NOT NULL,
            "Status" text NOT NULL,
            "FailureReason" text NULL,
            "PurchasedOn" date NOT NULL,
            "UploadedOn" date NOT NULL,
            "Store" character varying(120) NULL,
            "Total" numeric(12,2) NOT NULL,
            "Currency" character varying(3) NOT NULL,
            "Category" text NOT NULL,
            "Note" character varying(500) NULL,
            "HasImage" boolean NOT NULL,
            "Revision" integer NOT NULL,
            "RecognitionJson" text NULL,
            "CreatedAt" timestamp with time zone NOT NULL,
            "UpdatedAt" timestamp with time zone NOT NULL,
            "UserId" text NOT NULL,
            CONSTRAINT "PK_FinanceReceipts" PRIMARY KEY ("Id"),
            CONSTRAINT "FK_FinanceReceipts_AspNetUsers_UserId" FOREIGN KEY ("UserId") REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE
        );

        CREATE INDEX IF NOT EXISTS "IX_FinanceReceipts_Status"
            ON "FinanceReceipts" ("Status");

        CREATE INDEX IF NOT EXISTS "IX_FinanceReceipts_UserId_PurchasedOn"
            ON "FinanceReceipts" ("UserId", "PurchasedOn");

        CREATE TABLE IF NOT EXISTS "FinanceReceiptItems" (
            "Id" text NOT NULL,
            "ReceiptId" text NOT NULL,
            "Position" integer NOT NULL,
            "Name" character varying(200) NOT NULL,
            "Quantity" numeric(12,3) NULL,
            "Price" numeric(12,2) NULL,
            "Amount" numeric(12,2) NOT NULL,
            "Category" text NOT NULL,
            "CategorySource" text NOT NULL,
            CONSTRAINT "PK_FinanceReceiptItems" PRIMARY KEY ("Id"),
            CONSTRAINT "FK_FinanceReceiptItems_FinanceReceipts_ReceiptId" FOREIGN KEY ("ReceiptId") REFERENCES "FinanceReceipts" ("Id") ON DELETE CASCADE
        );

        CREATE INDEX IF NOT EXISTS "IX_FinanceReceiptItems_ReceiptId"
            ON "FinanceReceiptItems" ("ReceiptId");

        CREATE TABLE IF NOT EXISTS "FinanceReceiptImages" (
            "ReceiptId" text NOT NULL,
            "Data" bytea NOT NULL,
            "ContentType" text NOT NULL,
            CONSTRAINT "PK_FinanceReceiptImages" PRIMARY KEY ("ReceiptId"),
            CONSTRAINT "FK_FinanceReceiptImages_FinanceReceipts_ReceiptId" FOREIGN KEY ("ReceiptId") REFERENCES "FinanceReceipts" ("Id") ON DELETE CASCADE
        );

        CREATE TABLE IF NOT EXISTS "FinanceCategoryRules" (
            "UserId" text NOT NULL,
            "Key" character varying(100) NOT NULL,
            "Category" text NOT NULL,
            "UpdatedAt" timestamp with time zone NOT NULL,
            CONSTRAINT "PK_FinanceCategoryRules" PRIMARY KEY ("UserId", "Key"),
            CONSTRAINT "FK_FinanceCategoryRules_AspNetUsers_UserId" FOREIGN KEY ("UserId") REFERENCES "AspNetUsers" ("Id") ON DELETE CASCADE
        );

        CREATE SEQUENCE IF NOT EXISTS "FinanceReceiptRevisionSeq" AS integer CYCLE;

        ALTER TABLE "FinanceReceipts"
            ADD COLUMN IF NOT EXISTS "RecognitionModel" character varying(200) NULL,
            ADD COLUMN IF NOT EXISTS "PurchasedTime" time without time zone NULL,
            ADD COLUMN IF NOT EXISTS "Tags" text[] NOT NULL DEFAULT ARRAY[]::text[];
        """);
}
