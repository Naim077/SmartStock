using AIMS.Facade;
using AIMS.DataAccess;
using AIMS.Entities;
using AIMS.DataAccess.Implementation;
using AIMS.Web.Ui.Options;
using AIMS.Web.Ui.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.RateLimiting;
using System.Security.Claims;
using System.Threading.RateLimiting;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddControllersWithViews();

// Require authentication by default. Public endpoints must opt out explicitly
// with [AllowAnonymous], preventing new MVC endpoints from being exposed by mistake.
builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = options.DefaultPolicy;
});

// Apply per-IP and per-account throttles to login, customer portal and payment endpoints.
// The remote IP must come from a trusted reverse-proxy configuration in hosted deployments.
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, cancellationToken) =>
    {
        context.HttpContext.Response.Headers["Retry-After"] = "60";
        context.HttpContext.Response.ContentType = "application/problem+json";
        await context.HttpContext.Response.WriteAsync(
            """{"title":"Too many requests","status":429,"detail":"Please wait before trying this operation again."}""",
            cancellationToken);
    };

    static string PartitionKey(HttpContext context)
    {
        var ip = context.Connection.RemoteIpAddress?.MapToIPv6().ToString() ?? "unknown";
        var userId = context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "anonymous";
        return $"{ip}:{userId}";
    }

    options.AddPolicy("Authentication", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            PartitionKey(context),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));

    options.AddPolicy("CustomerPortal", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            PartitionKey(context),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 90,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));

    options.AddPolicy("GatewayPayments", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            PartitionKey(context),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 120,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));

    options.AddPolicy("GuestCheckout", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            PartitionKey(context),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 12,
                Window = TimeSpan.FromMinutes(15),
                QueueLimit = 0,
                AutoReplenishment = true
            }));

    // FR-AI-04: limit prompts per signed-in account and client address.
    options.AddPolicy("AiAssistant", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            PartitionKey(context),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
});

// AIMS DataAccess + Facade + ApplicationDbContext
builder.Services.AddAIMSFacade(builder.Configuration);

// Persist Data Protection keys in a private, writable folder beside the deployed app.
// Do not use Environment.ContentRootPath or the process working directory here: under
// some IIS/shared-host configurations those can resolve to the Windows system profile.
var configuredDataProtectionKeysPath = builder.Configuration["DataProtection:KeysPath"];
var dataProtectionKeysPath = string.IsNullOrWhiteSpace(configuredDataProtectionKeysPath)
    ? Path.Combine(AppContext.BaseDirectory, "App_Data", "DataProtection-Keys")
    : Path.IsPathRooted(configuredDataProtectionKeysPath)
        ? configuredDataProtectionKeysPath
        : Path.Combine(AppContext.BaseDirectory, configuredDataProtectionKeysPath);

dataProtectionKeysPath = Path.GetFullPath(dataProtectionKeysPath);

try
{
    Directory.CreateDirectory(dataProtectionKeysPath);
}
catch (UnauthorizedAccessException exception)
{
    throw new InvalidOperationException(
        $"The IIS application identity cannot write to the ASP.NET Core Data Protection key directory '{dataProtectionKeysPath}'. " +
        "Set DataProtection:KeysPath to a persistent private folder with read/write permission for the application pool identity.",
        exception);
}

builder.Services.AddDataProtection()
    .SetApplicationName("SmartStock.AIMS")
    .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeysPath));

// AI Assistant integration delegated to AIMS.Services Web API
builder.Services.Configure<AiServiceApiOptions>(
    builder.Configuration.GetSection(AiServiceApiOptions.SectionName));
builder.Services.AddSingleton<AiApiKeyProtector>();
builder.Services.AddScoped<SmtpInvitationEmailSender>();
builder.Services.AddScoped<IInvitationEmailSender>(sp => sp.GetRequiredService<SmtpInvitationEmailSender>());
builder.Services.AddScoped<IAccountRecoveryEmailSender>(sp => sp.GetRequiredService<SmtpInvitationEmailSender>());
builder.Services.AddHttpClient("AiServicesApi");
builder.Services.AddScoped<IAiAssistantService, AiServicesApiClient>();

// SSLCommerz payment gateway integration
builder.Services.Configure<SslCommerzOptions>(
    builder.Configuration.GetSection(SslCommerzOptions.SectionName));
builder.Services.AddHttpClient<ISslCommerzService, SslCommerzService>();
builder.Services.AddScoped<SslCommerzReconciliationService>();
builder.Services.AddHostedService<SslCommerzReconciliationWorker>();

// Reserve customer checkout stock while SSLCommerz is processing payment.
builder.Services.AddScoped<CustomerCheckoutReservationService>();
builder.Services.AddHostedService<CheckoutReservationCleanupWorker>();

// Periodic inventory health checks create and resolve low-stock and expiry alerts.
builder.Services.AddScoped<InventoryAlertCheckService>();
builder.Services.AddHostedService<InventoryAlertCheckWorker>();

// Daily stock reconciliation compares movement history with balance projections.
// It raises Owner-visible alerts but never adjusts stock automatically.
builder.Services.AddScoped<StockReconciliationService>();
builder.Services.AddHostedService<StockReconciliationWorker>();

// Demand forecasting via AIMS.ML FastAPI sidecar (XGBoost UBJSON) with Moving Average fallback.
builder.Services.Configure<DemandForecastOptions>(
    builder.Configuration.GetSection(DemandForecastOptions.SectionName));
builder.Services.AddHttpClient<IAimsMlClient, AimsMlClient>();
builder.Services.AddScoped<DemandForecastService>();

// ASP.NET Core Identity
builder.Services
    .AddIdentity<IdentityUser<Guid>, IdentityRole<Guid>>(options =>
    {
        // Password settings
        options.Password.RequiredLength = 12;
        options.Password.RequireDigit = true;
        options.Password.RequireUppercase = true;
        options.Password.RequireLowercase = true;
        options.Password.RequireNonAlphanumeric = false;

        // User settings
        options.User.RequireUniqueEmail = true;

        // Lockout settings
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan =
            TimeSpan.FromMinutes(15);
    })
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddDefaultTokenProviders();

// Revalidate security stamps frequently so role, password and deactivation changes revoke sessions promptly.
builder.Services.Configure<SecurityStampValidatorOptions>(options =>
{
    options.ValidationInterval = TimeSpan.FromSeconds(45);
});

builder.Services.Configure<DataProtectionTokenProviderOptions>(options =>
{
    options.TokenLifespan = TimeSpan.FromMinutes(30);
});

// Authentication cookie settings
builder.Services.ConfigureApplicationCookie(options =>
{
    options.LoginPath = "/Account/Login";
    options.AccessDeniedPath = "/Account/AccessDenied";
    options.ExpireTimeSpan = TimeSpan.FromMinutes(30);
    options.SlidingExpiration = true;

    // Keep the original session start in protected ticket properties. Sliding
    // renewal preserves Items, so activity cannot extend a session beyond 12 hours.
    const string sessionStartedKey = "SmartStock.SessionStartedUtc";
    var identityValidation = options.Events.OnValidatePrincipal;

    options.Events.OnSigningIn = context =>
    {
        if (!context.Properties.Items.ContainsKey(sessionStartedKey))
        {
            context.Properties.Items[sessionStartedKey] =
                DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        return Task.CompletedTask;
    };

    options.Events.OnValidatePrincipal = async context =>
    {
        long startedSeconds = 0;
        var hasStart = context.Properties.Items.TryGetValue(sessionStartedKey, out var startedValue) &&
                       long.TryParse(startedValue, out startedSeconds);

        if (!hasStart ||
            DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds(startedSeconds) >= TimeSpan.FromHours(12))
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
            return;
        }

        // Preserve ASP.NET Core Identity security-stamp revalidation.
        if (identityValidation != null)
            await identityValidation(context);
    };
});

var app = builder.Build();

// Seed employee roles and the separate customer portal role.
using (var scope = app.Services.CreateScope())
{
    var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
    var defaultRoles = new[] { "Owner", "Manager", "Sales Staff", "Storekeeper", "Customer" };

    foreach (var roleName in defaultRoles)
    {
        if (!await roleManager.RoleExistsAsync(roleName))
        {
            await roleManager.CreateAsync(new IdentityRole<Guid> { Name = roleName });
        }
    }

    // Guest checkout requires a persisted audit actor because posting and idempotency
    // rows reference UserProfile. This account has no password and no application role;
    // it is not a customer login and is never linked to a Customer record.
    var userManager = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser<Guid>>>();
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

    // SmartStock business dates and displayed timestamps use Bangladesh Standard Time.
    // Keep audit/event timestamps in UTC, but normalize any older business setting to UTC+06:00.
    var businessSettings = await db.BusinessSettingses
        .OrderBy(x => x.SettingsId)
        .FirstOrDefaultAsync();
    if (businessSettings != null &&
        !string.Equals(businessSettings.TimeZoneId, BangladeshTime.TimeZoneId, StringComparison.OrdinalIgnoreCase))
    {
        businessSettings.TimeZoneId = BangladeshTime.TimeZoneId;
        businessSettings.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync();
    }

    // The Walk-in customer is a protected POS system record. Provision it at
    // startup so existing databases created before this seeder also receive it.
    // Repair legacy rows too: older deployments could leave this system customer
    // inactive, which hid it from the Sales form's active-customer selector.
    // The filtered unique index on IsWalkIn protects against duplicate records.
    var walkInCustomer = await db.Customers.SingleOrDefaultAsync(x => x.IsWalkIn);
    if (walkInCustomer == null)
    {
        var newWalkInCustomer = WalkInCustomerProvisioning.Create();
        db.Customers.Add(newWalkInCustomer);
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException)
        {
            // Multiple application instances may start at the same time. If
            // another instance inserted the unique Walk-in row first, reload it
            // and enforce the same protected system-account settings.
            db.Entry(newWalkInCustomer).State = EntityState.Detached;
            walkInCustomer = await db.Customers.SingleOrDefaultAsync(x => x.IsWalkIn);
            if (walkInCustomer == null)
                throw;

            if (WalkInCustomerProvisioning.EnsureRequiredState(walkInCustomer))
                await db.SaveChangesAsync();
        }
    }
    else if (WalkInCustomerProvisioning.EnsureRequiredState(walkInCustomer))
    {
        // This also reactivates a legacy Walk-in row that was archived before
        // this system account became protected from customer status changes.
        await db.SaveChangesAsync();
    }

    var guestActor = await userManager.FindByIdAsync(GuestCheckoutIdentity.ActorUserId.ToString());
    if (guestActor == null)
    {
        guestActor = new IdentityUser<Guid>
        {
            Id = GuestCheckoutIdentity.ActorUserId,
            UserName = GuestCheckoutIdentity.UserName,
            // Identity requires a non-empty email when RequireUniqueEmail is enabled.
            // .invalid is a reserved non-routable domain for this internal service identity.
            Email = "guest-checkout@smartstock.invalid",
            EmailConfirmed = true,
            LockoutEnabled = true,
            LockoutEnd = DateTimeOffset.MaxValue
        };
        var createGuestActor = await userManager.CreateAsync(guestActor);
        if (!createGuestActor.Succeeded)
            throw new InvalidOperationException(
                "The internal Guest Checkout audit identity could not be provisioned: " +
                string.Join("; ", createGuestActor.Errors.Select(x => x.Description)));
    }

    var guestRoles = await userManager.GetRolesAsync(guestActor);
    if (guestRoles.Count > 0)
    {
        var removeGuestRoles = await userManager.RemoveFromRolesAsync(guestActor, guestRoles);
        if (!removeGuestRoles.Succeeded)
            throw new InvalidOperationException("The Guest Checkout audit identity must not have application roles.");
    }

    var guestProfile = await db.UserProfiles.SingleOrDefaultAsync(
        x => x.UserId == GuestCheckoutIdentity.ActorUserId);
    if (guestProfile == null)
    {
        db.UserProfiles.Add(new UserProfile
        {
            UserId = GuestCheckoutIdentity.ActorUserId,
            DisplayName = "Guest checkout service",
            IsActive = false,
            MustChangePassword = false,
            CreatedUtc = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
    }
    else if (guestProfile.IsActive)
    {
        // The actor is intentionally disabled for interactive sign-in.
        guestProfile.IsActive = false;
        guestProfile.DisplayName = "Guest checkout service";
        await db.SaveChangesAsync();
    }
}


// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();

// Security headers are applied to MVC, API, and static-file responses.
app.Use(async (context, next) =>
{
    context.Response.OnStarting(() =>
    {
        var headers = context.Response.Headers;
        headers["Content-Security-Policy"] =
            "default-src 'self'; base-uri 'self'; object-src 'none'; frame-ancestors 'none'; " +
            "form-action 'self' https://sandbox.sslcommerz.com https://securepay.sslcommerz.com; " +
            "img-src 'self' data: blob: https:; font-src 'self' data: https:; " +
            "style-src 'self' 'unsafe-inline' https:; script-src 'self' 'unsafe-inline' https:; " +
            "connect-src 'self' https:; frame-src 'none'";
        headers["X-Content-Type-Options"] = "nosniff";
        headers["X-Frame-Options"] = "DENY";
        headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
        headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
        return Task.CompletedTask;
    });

    await next();
});

app.UseStaticFiles();

app.UseRouting();

app.UseAuthentication(); // IMPORTANT: Before Authorization
app.UseRateLimiter();

// Owner-issued temporary passwords are single-use setup credentials. Until changed,
// an authenticated employee can reach only the change-password and logout endpoints.
app.Use(async (context, next) =>
{
    if (context.User.Identity?.IsAuthenticated == true &&
        Guid.TryParse(context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out var userId))
    {
        var path = context.Request.Path;
        var isAllowed = path.StartsWithSegments("/Account/ChangePassword") ||
                        path.StartsWithSegments("/Account/Logout");
        if (!isAllowed)
        {
            await using var scope = context.RequestServices.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var mustChangePassword = await db.UserProfiles.AsNoTracking()
                .AnyAsync(x => x.UserId == userId && x.IsActive && x.MustChangePassword);

            if (mustChangePassword)
            {
                context.Response.Redirect("/Account/ChangePassword");
                return;
            }
        }
    }

    await next();
});

app.UseAuthorization();

// Capture server-side authorization denials without storing query strings,
// which may contain customer data or one-time tokens.
app.Use(async (context, next) =>
{
    await next();

    if (context.Response.StatusCode != StatusCodes.Status403Forbidden)
        return;

    try
    {
        await using var scope = context.RequestServices.CreateAsyncScope();
        var audit = scope.ServiceProvider.GetRequiredService<AuditTrailWriter>();
        var actorId = Guid.TryParse(
            context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value,
            out var parsedActor) ? parsedActor : (Guid?)null;
        var actorType = context.User.Identity?.IsAuthenticated == true
            ? context.User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value ?? "AuthenticatedUser"
            : "Anonymous";

        await audit.WriteAsync(
            "Authorization.AccessDenied",
            "Denied",
            "HttpRequest",
            context.Request.Path.Value ?? "/",
            actorId,
            actorType,
            after: new { Method = context.Request.Method, StatusCode = context.Response.StatusCode });
    }
    catch (Exception ex)
    {
        context.RequestServices.GetRequiredService<ILoggerFactory>()
            .CreateLogger("SmartStock.SecurityAudit")
            .LogError(ex, "Could not persist the authorization-denial audit event.");
    }
});

app.MapStaticAssets();

// Explicit customer-facing and branch-operation routes keep payment return links
// and the pickup queue stable even if the application's default route changes.
app.MapControllerRoute(
    name: "customer-invoice",
    pattern: "CustomerPortal/Invoice/{id:long}",
    defaults: new { controller = "CustomerPortal", action = "Invoice" })
    .WithStaticAssets();

app.MapControllerRoute(
    name: "pickup-orders",
    pattern: "PickupOrders/{action=Index}/{id?}",
    defaults: new { controller = "PickupOrders" })
    .WithStaticAssets();

app.MapControllerRoute(
    name: "home-index",
    pattern: "Home/Index",
    defaults: new { controller = "Home", action = "Index" })
    .WithStaticAssets();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Account}/{action=Login}/{id?}")
    .WithStaticAssets();


app.Run();
