using System.IO.Compression;
using System.Text;
using System.Security.Claims;
using System.Threading.RateLimiting;
using FluentValidation;
using FluentValidation.AspNetCore;
using IPCManagement.Api.Data;
using IPCManagement.Api.HealthChecks;
using IPCManagement.Api.Middlewares;
using IPCManagement.Api;
using IPCManagement.Api.Helpers;
using IPCManagement.Api.Features.Inventory.Services;
using IPCManagement.Api.OpenApi;
using IPCManagement.Api.Security;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.IdentityModel.Tokens;
using Serilog;
using Serilog.Events;
using Serilog.Formatting.Compact;

// ── Serilog bootstrap ───────────────────────────────────────────────────────
// Log ghi ra JSON (CompactJsonFormatter) để máy parse được; console giữ dạng người đọc khi Development.
var environmentName = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")
    ?? Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT");
var isDevelopmentEnvironment = string.Equals(
    environmentName, Environments.Development, StringComparison.OrdinalIgnoreCase);

var disableFileSinkEnv = Environment.GetEnvironmentVariable("LOGGING_DISABLE_FILE_SINK");
var isRenderRuntime = string.Equals(
    Environment.GetEnvironmentVariable("RENDER"), "true", StringComparison.OrdinalIgnoreCase);
var disableFileSink = string.Equals(disableFileSinkEnv, "true", StringComparison.OrdinalIgnoreCase)
    || string.Equals(disableFileSinkEnv, "1", StringComparison.Ordinal)
    || (!isDevelopmentEnvironment && isRenderRuntime);

var loggerConfiguration = new LoggerConfiguration()
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
    .MinimumLevel.Override("Microsoft.Hosting.Lifetime", LogEventLevel.Information)
    .MinimumLevel.Override("Microsoft.EntityFrameworkCore.Database.Command", LogEventLevel.Warning)
    .Enrich.FromLogContext();

if (!disableFileSink)
{
    // Ghi file chạy nền để I/O đĩa không chặn request thread (tự tắt trên container đĩa tạm như Render).
    loggerConfiguration.WriteTo.Async(sink => sink.File(
        formatter: new CompactJsonFormatter(),
        path: "logs/ipc-.jsonl",
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: 30));
}

if (isDevelopmentEnvironment)
{
    loggerConfiguration.WriteTo.Console(outputTemplate:
        "[{Timestamp:HH:mm:ss} {Level:u3} cid:{CorrelationId}] {Message:lj}{NewLine}{Exception}");
}
else
{
    loggerConfiguration.WriteTo.Console(new CompactJsonFormatter());
}

Log.Logger = loggerConfiguration.CreateLogger();

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog();

// ── Cookie policy ───────────────────────────────────────────────────────────
// Ngoài Development, cookie refresh-token bắt buộc có cờ Secure dù controller nhận request nào.
builder.Services.Configure<CookiePolicyOptions>(options =>
{
    options.MinimumSameSitePolicy = SameSiteMode.Unspecified;   // giữ nguyên SameSite controller đặt
    options.Secure = builder.Environment.IsDevelopment()
        ? CookieSecurePolicy.SameAsRequest
        : CookieSecurePolicy.Always;
});

DeploymentConfigurationValidator.Validate(builder.Configuration, builder.Environment);

builder.Services.AddBackendServices(builder.Configuration);
builder.Services.AddScoped<IOperationalWarehouseResolver, OperationalWarehouseResolver>();

builder.Services.AddOptions<JwtSettings>()
    .Bind(builder.Configuration.GetSection(JwtSettings.SectionName))
    .ValidateDataAnnotations()
    .Validate(settings => settings.SecretKey.Trim().Length >= 32,
        "JwtSettings:SecretKey must be at least 32 characters long.")
    .Validate(settings => settings.ExpiryMinutes > 0,
        "JwtSettings:ExpiryMinutes must be greater than 0.")
    .Validate(settings => settings.RefreshExpiryDays > 0,
        "JwtSettings:RefreshExpiryDays must be greater than 0.")
    .ValidateOnStart();

var jwtSettings = builder.Configuration.GetSection(JwtSettings.SectionName)
    .Get<JwtSettings>()
    ?? throw new InvalidOperationException("JwtSettings is not configured.");

builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(options =>
{
    options.MapInboundClaims = false;
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSettings.SecretKey)),
        ValidateIssuer = true,
        ValidIssuer = jwtSettings.Issuer,
        ValidateAudience = true,
        ValidAudience = jwtSettings.Audience,
        ValidateLifetime = true,
        ClockSkew = TimeSpan.Zero
    };

    options.Events = new JwtBearerEvents
    {
        OnChallenge = context =>
        {
            context.HandleResponse();
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.ContentType = "application/json";
            return context.Response.WriteAsync(
                """{"success":false,"message":"Chưa đăng nhập hoặc token hết hạn."}""");
        },
        OnForbidden = context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            context.Response.ContentType = "application/json";
            return context.Response.WriteAsync(
                """{"success":false,"message":"Không có quyền thực hiện hành động này."}""");
        }
    };
});

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(AuthorizationPolicies.AdminAccess, policy =>
        policy.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.AdminRoles));
    options.AddPolicy(AuthorizationPolicies.CatalogAccess, policy =>
        policy.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.CatalogRoles));
    options.AddPolicy(AuthorizationPolicies.CatalogReadAccess, policy =>
        policy.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.CatalogReadRoles));
    options.AddPolicy(AuthorizationPolicies.CoordinationAccess, policy =>
        policy.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.CoordinationRoles));
    options.AddPolicy(AuthorizationPolicies.InventoryAccess, policy =>
        policy.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.InventoryRoles));
    options.AddPolicy(AuthorizationPolicies.InventoryReceiptReadAccess, policy =>
        policy.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.InventoryReceiptReadRoles));
    options.AddPolicy(AuthorizationPolicies.InventoryApproveAccess, policy =>
        policy.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.InventoryApproveRoles));
    options.AddPolicy(AuthorizationPolicies.InventoryIssueAccess, policy =>
        policy.RequireAuthenticatedUser().RequireRole(
            AuthorizationPolicies.InventoryRoles.Concat(AuthorizationPolicies.ProductionRoles).ToArray()));
    options.AddPolicy(AuthorizationPolicies.SupplementalMaterialRequestReadAccess, policy =>
        policy.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.SupplementalMaterialRequestReadRoles));
    options.AddPolicy(AuthorizationPolicies.ProductionAccess, policy =>
        policy.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.ProductionRoles));
    options.AddPolicy(AuthorizationPolicies.DemandGenerateAccess, policy =>
        policy.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.CoordinationRoles));
    options.AddPolicy(AuthorizationPolicies.PurchaseAccess, policy =>
        policy.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.PurchaseRoles));
    options.AddPolicy(AuthorizationPolicies.PurchaseOrderReadAccess, policy =>
        policy.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.PurchaseOrderReadRoles));
    options.AddPolicy(AuthorizationPolicies.PurchaseGenerateAccess, policy =>
        policy.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.PurchaseRoles));
    options.AddPolicy(AuthorizationPolicies.WarehouseAccess, policy =>
        policy.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.WarehouseRoles));
    options.AddPolicy(AuthorizationPolicies.WarehouseCatalogAccess, policy =>
        policy.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.WarehouseCatalogRoles));
    options.AddPolicy(AuthorizationPolicies.WarehouseSelectorAccess, policy =>
        policy.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.WarehouseSelectorRoles));
    options.AddPolicy(AuthorizationPolicies.WarehousePurchaseReceive, policy =>
        policy.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.WarehousePurchaseReceiveRoles));
    options.AddPolicy(AuthorizationPolicies.ReportAccess, policy =>
        policy.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.ReportRoles));
    options.AddPolicy(AuthorizationPolicies.ReconciliationReadAccess, policy =>
        policy.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.ReconciliationReadRoles));
    options.AddPolicy(AuthorizationPolicies.ReconciliationTransactionHistoryAccess, policy =>
        policy.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.ReconciliationTransactionHistoryRoles));
    options.AddPolicy(AuthorizationPolicies.ReconciliationRegisterReadAccess, policy =>
        policy.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.ReconciliationRegisterReadRoles));
    options.AddPolicy(AuthorizationPolicies.ReconciliationSourceReadAccess, policy =>
        policy.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.ReconciliationSourceReadRoles));
    options.AddPolicy(AuthorizationPolicies.ReconciliationSourceEditAccess, policy =>
        policy.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.ReconciliationSourceEditRoles));
    options.AddPolicy(AuthorizationPolicies.ReconciliationWarehouseReadAccess, policy =>
        policy.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.ReconciliationWarehouseReadRoles));
    options.AddPolicy(AuthorizationPolicies.ReconciliationFrozenBomReadAccess, policy =>
        policy.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.ReconciliationWarehouseReadRoles
            .Concat(AuthorizationPolicies.ReconciliationSourceReadRoles)));
    options.AddPolicy(AuthorizationPolicies.ReconciliationKitchenAccess, policy =>
        policy.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.ReconciliationKitchenRoles));
    options.AddPolicy(AuthorizationPolicies.ReconciliationDispositionAccess, policy =>
        policy.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.ReconciliationDecisionRoles));
    options.AddPolicy(AuthorizationPolicies.ReconciliationCompleteAccess, policy =>
        policy.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.ReconciliationDecisionRoles));
    options.AddPolicy(AuthorizationPolicies.ReconciliationSupplementalDemandWriteAccess, policy =>
        policy.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.ReconciliationSupplementalDemandWriteRoles));
    options.AddPolicy(AuthorizationPolicies.ReconciliationSupplementalDemandReadAccess, policy =>
        policy.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.ReconciliationSupplementalDemandReadRoles));
    options.AddPolicy(AuthorizationPolicies.ReconciliationSupplementalDemandApproveAccess, policy =>
        policy.RequireAuthenticatedUser().RequireRole(AuthorizationPolicies.ReconciliationDecisionRoles));
});

var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
    ?? Array.Empty<string>();

builder.Services.AddCors(options =>
{
    options.AddPolicy("FrontendPolicy", policy =>
    {
        // Trình duyệt chỉ đọc được header lạ khi nó nằm trong Access-Control-Expose-Headers;
        // thiếu dòng này thì FE không lấy được mã tra cứu lỗi để hiển thị cho người dùng.
        if (builder.Environment.IsDevelopment())
        {
            policy.SetIsOriginAllowed(_ => true).AllowAnyHeader().AllowAnyMethod().AllowCredentials()
                .WithExposedHeaders(CorrelationIdMiddleware.HeaderName, "Content-Disposition");
        }
        else
        {
            policy.WithOrigins(allowedOrigins).AllowAnyHeader().AllowAnyMethod().AllowCredentials()
                .WithExposedHeaders(CorrelationIdMiddleware.HeaderName, "Content-Disposition");
        }
    });
});

builder.Services.AddApiContractServices();

// ── Health checks ───────────────────────────────────────────────────────────
// /health/live  : chỉ khẳng định process còn sống, KHÔNG chạm DB (liveness probe).
// /health/ready : mở kết nối MySQL thật (readiness probe + harness Shipyard).
// Timeout 5s để MySQL chết không làm probe treo theo retry của EnableRetryOnFailure.
builder.Services.AddHealthChecks()
    .AddCheck(
        "self",
        () => HealthCheckResult.Healthy("API process đang chạy."),
        tags: new[] { "live" })
    .AddCheck<DatabaseHealthCheck>(
        "database",
        failureStatus: HealthStatus.Unhealthy,
        tags: new[] { "ready" },
        timeout: TimeSpan.FromSeconds(5))
    // Schema cũ có thể thiếu bảng/cột mà model hiện hành luôn query. Chặn readiness để
    // traffic không lọt vào runtime không tương thích và biến thành chuỗi endpoint 500.
    .AddCheck<MigrationHealthCheck>(
        "migrations",
        failureStatus: HealthStatus.Unhealthy,
        tags: new[] { "ready" },
        timeout: TimeSpan.FromSeconds(5))
    .AddCheck<LifecycleOutboxHealthCheck>(
        "lifecycle-outbox",
        failureStatus: HealthStatus.Degraded,
        tags: new[] { "ready" },
        timeout: TimeSpan.FromSeconds(5));

builder.Services.AddMemoryCache();
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProvider>();
    options.Providers.Add<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProvider>();
});
builder.Services.Configure<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProviderOptions>(options =>
{
    options.Level = CompressionLevel.Fastest;
});
builder.Services.Configure<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProviderOptions>(options =>
{
    options.Level = CompressionLevel.Fastest;
});

// ── FluentValidation ────────────────────────────────────────────────────────
builder.Services.AddFluentValidationAutoValidation();
builder.Services.AddValidatorsFromAssemblyContaining<Program>();

// ── Rate Limiting (được tích hợp sẵn trong ASP.NET Core 7+) ──────────────────────
// PermitLimit đọc từ config để có thể nới tạm khi đo tải (RUNBOOK tools/perf);
// không cấu hình thì giữ nguyên giá trị production là 100.
var apiPermitLimit = builder.Configuration.GetValue<int?>("RateLimiting:ApiPermitLimit") ?? 100;
builder.Services.AddRateLimiter(opts =>
{
    // Policy cho Auth: 5 lần / 1 phút theo IP (chống brute-force; nới lỏng khi Development/Testing)
    opts.AddPolicy("auth-strict", context =>
        RateLimitPartition.GetFixedWindowLimiter(GetRateLimitPartitionKey(context), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = builder.Environment.IsDevelopment() ? 10000 : 5,
            Window = TimeSpan.FromMinutes(1),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 0
        }));

    // Policy cho API nói chung: 100 lần / 1 phút theo user, fallback theo IP
    opts.AddPolicy("api-general", context =>
        RateLimitPartition.GetSlidingWindowLimiter(GetRateLimitPartitionKey(context), _ => new SlidingWindowRateLimiterOptions
        {
            PermitLimit = apiPermitLimit,
            Window = TimeSpan.FromMinutes(1),
            SegmentsPerWindow = 6,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 10
        }));

    // api-general làm GLOBAL limiter: mọi endpoint bị giới hạn mặc định (opt-out thay vì opt-in).
    // Endpoint muốn thoát phải khai báo [DisableRateLimiting] — RateLimitingMiddleware bỏ qua
    // cả global limiter khi thấy metadata đó. Endpoint đã gắn policy riêng (vd. auth-strict)
    // vẫn giữ nguyên hạn mức chặt hơn vì phải qua cả hai limiter.
    opts.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        RateLimitPartition.GetSlidingWindowLimiter(GetRateLimitPartitionKey(context), _ => new SlidingWindowRateLimiterOptions
        {
            PermitLimit = apiPermitLimit,
            Window = TimeSpan.FromMinutes(1),
            SegmentsPerWindow = 6,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 10
        }));

    opts.OnRejected = (context, cancellationToken) =>
        RateLimitRejectionWriter.WriteAsync(context.HttpContext, context.Lease, cancellationToken);
});

static string GetRateLimitPartitionKey(HttpContext context)
{
    var userId = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
    if (!string.IsNullOrWhiteSpace(userId))
    {
        return $"user:{userId}";
    }

    var remoteIp = context.Connection.RemoteIpAddress?.ToString();
    return string.IsNullOrWhiteSpace(remoteIp) ? "anonymous" : $"ip:{remoteIp}";
}

var app = builder.Build();

await using (var startupScope = app.Services.CreateAsyncScope())
{
    if (app.Environment.IsDevelopment())
    {
        var startupDb = startupScope.ServiceProvider.GetRequiredService<IpcManagementContext>();
        await MigrationHealthCheck.EnsurePendingMigrationsAppliedAsync(startupDb, app.Logger);
    }

    var operationalWarehouseResolver = startupScope.ServiceProvider
        .GetRequiredService<IOperationalWarehouseResolver>();
    await DeploymentConfigurationValidator.ValidateOperationalWarehouseAsync(
        operationalWarehouseResolver);
}

// ── Security headers ────────────────────────────────────────────────────────
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers["X-Content-Type-Options"] = "nosniff";
    headers["X-Frame-Options"] = "DENY";

    // API chỉ trả JSON nên khóa CSP chặt nhất; riêng Swagger UI (chỉ có ở Development)
    // cần script/style nội tuyến nên được miễn.
    if (!context.Request.Path.StartsWithSegments("/swagger")
        && !context.Request.Path.StartsWithSegments("/openapi"))
    {
        headers["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'; base-uri 'none'";
    }

    await next();
});

app.UseCookiePolicy();

app.UseMiddleware<CorrelationIdMiddleware>();

// Access log cho mọi request (trước đây không có bất kỳ access log nào).
// Đặt ngoài ExceptionMiddleware để status code ghi nhận là status code cuối cùng trả về client.
app.UseSerilogRequestLogging();

app.UseExceptionMiddleware();

if (app.Environment.IsDevelopment())
{
    app.UseApiContractDocumentation();
}

app.UseMiddleware<SampleDataProductionGuardMiddleware>();

app.MapGet("/", () =>
{
    if (app.Environment.IsDevelopment())
    {
        return Results.Redirect("/swagger");
    }

    return Results.Ok(new
    {
        message = "IPC Management API is running."
    });
}).DisableRateLimiting();

// ── Health endpoints ────────────────────────────────────────────────────────
// Probe phải luôn trả lời được kể cả khi hạn mức đã cạn → DisableRateLimiting.
app.MapHealthChecks("/health/live", HealthEndpointOptions.CreateLive())
    .DisableRateLimiting().AllowAnonymous();

app.MapHealthChecks("/health/ready", HealthEndpointOptions.CreateReady())
    .DisableRateLimiting().AllowAnonymous();

app.UseResponseCompression();
app.UseHttpsRedirection();
app.UseCors("FrontendPolicy");
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
app.MapControllers();

app.Lifetime.ApplicationStarted.Register(() =>
{
    Log.Information("IPC Management API started in {Environment}", app.Environment.EnvironmentName);

    foreach (var url in app.Urls)
    {
        Log.Information("Listening on {Url}", url);

        if (app.Environment.IsDevelopment())
        {
            Log.Information("Swagger UI available at {SwaggerUrl}", $"{url.TrimEnd('/')}/swagger");
        }
    }

    // Chạy làm ấm auth/EF nền sau khi Kestrel đã mở cổng để rút ngắn thời gian phản hồi /health/live khi cold start.
    _ = Task.Run(() => WarmAuthPathAsync(app.Services, app.Lifetime.ApplicationStopping));
});

static async Task WarmAuthPathAsync(IServiceProvider services, CancellationToken cancellationToken)
{
    if (cancellationToken.IsCancellationRequested)
    {
        return;
    }

    var startedAt = System.Diagnostics.Stopwatch.StartNew();
    try
    {
        await using var scope = services.CreateAsyncScope();
        var userRepository = scope.ServiceProvider.GetRequiredService<
            IPCManagement.Api.Data.Repositories.IUserRepository>();
        var tokenService = scope.ServiceProvider.GetRequiredService<
            IPCManagement.Api.Features.Auth.Services.ITokenService>();

        // Compile the login query/provider path without reading a real account.
        await userRepository.FindByUsernameAsync($"__auth_warmup_{Guid.NewGuid():N}");

        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        // JIT token and response serialization paths without creating a session or DB row.
        var warmupUser = new IPCManagement.Api.Features.Auth.Contracts.UserInfoDto
        {
            UserId = Guid.Empty.ToString(),
            Username = "warmup",
            FullName = "warmup",
            RoleCode = "WARMUP",
            RoleName = "Warmup",
            IsActive = false
        };
        var warmupResponse = new IPCManagement.Api.Features.Auth.Contracts.LoginResponseDto
        {
            AccessToken = tokenService.GenerateAccessToken(
                warmupUser.UserId,
                warmupUser.Username,
                warmupUser.FullName,
                warmupUser.RoleName),
            User = warmupUser
        };
        _ = System.Text.Json.JsonSerializer.Serialize(
            ApiResponse<IPCManagement.Api.Features.Auth.Contracts.LoginResponseDto>
                .SuccessResult(warmupResponse));

        Log.Information("Auth cold path warmed in {ElapsedMs} ms", startedAt.Elapsed.TotalMilliseconds);
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
        // App đang dừng, bỏ qua warmup nền.
    }
    catch (Exception ex)
    {
        // Readiness remains authoritative. A transient DB outage must not hide the real health status.
        Log.Warning(ex, "Auth cold-path warmup failed; readiness will report database state");
    }
}

try
{
    app.Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "IPC Management API dừng bất thường");
    throw;
}
finally
{
    // Bắt buộc với WriteTo.Async: đẩy nốt log còn trong hàng đợi trước khi process thoát.
    Log.CloseAndFlush();
}

public partial class Program;
