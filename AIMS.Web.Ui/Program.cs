using AIMS.Facade;
using AIMS.DataAccess;
using AIMS.Web.Ui.Options;
using AIMS.Web.Ui.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddControllersWithViews();

// Require authentication by default. Public endpoints must opt out explicitly
// with [AllowAnonymous], preventing new MVC endpoints from being exposed by mistake.
builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = options.DefaultPolicy;
});

// AIMS DataAccess + Facade + ApplicationDbContext
builder.Services.AddAIMSFacade(builder.Configuration);

// Share Data Protection key ring with AIMS.Services so encrypted AI API keys work across both apps.
var dataProtectionKeysPath = builder.Configuration["DataProtection:KeysPath"];
if (string.IsNullOrWhiteSpace(dataProtectionKeysPath))
{
    dataProtectionKeysPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SmartStock",
        "DataProtection-Keys");
}
Directory.CreateDirectory(dataProtectionKeysPath);
builder.Services.AddDataProtection()
    .SetApplicationName("SmartStock.AIMS")
    .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeysPath));

// AI Assistant integration delegated to AIMS.Services Web API
builder.Services.Configure<AiServiceApiOptions>(
    builder.Configuration.GetSection(AiServiceApiOptions.SectionName));
builder.Services.AddSingleton<AiApiKeyProtector>();
builder.Services.AddHttpClient("AiServicesApi");
builder.Services.AddScoped<IAiAssistantService, AiServicesApiClient>();

// SSLCommerz payment gateway integration
builder.Services.Configure<SslCommerzOptions>(
    builder.Configuration.GetSection(SslCommerzOptions.SectionName));
builder.Services.AddHttpClient<ISslCommerzService, SslCommerzService>();

// ASP.NET Core Identity
builder.Services
    .AddIdentity<IdentityUser<Guid>, IdentityRole<Guid>>(options =>
    {
        // Password settings
        options.Password.RequiredLength = 8;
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

// Revalidate security stamps frequently so role, password and deactivation changes revoke sessions promptly.\nbuilder.Services.Configure<SecurityStampValidatorOptions>(options =>\n{\n    options.ValidationInterval = TimeSpan.FromSeconds(45);\n});\n\nbuilder.Services.Configure<DataProtectionTokenProviderOptions>(options =>\n{\n    options.TokenLifespan = TimeSpan.FromMinutes(30);\n});\n\n// Authentication cookie settings
builder.Services.ConfigureApplicationCookie(options =>
{
    options.LoginPath = "/Account/Login";
    options.AccessDeniedPath = "/Account/AccessDenied";
    options.ExpireTimeSpan = TimeSpan.FromMinutes(30);
    options.SlidingExpiration = true;
});

var app = builder.Build();

// Seed the four application roles used by the administration UI.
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
}


// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();

app.UseStaticFiles();

app.UseRouting();

app.UseAuthentication(); // IMPORTANT: Before Authorization

app.UseAuthorization();

app.MapStaticAssets();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Account}/{action=Login}/{id?}")
    .WithStaticAssets();


app.Run();
