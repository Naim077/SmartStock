using AIMS.Facade;
using AIMS.Services.Options;
using AIMS.Services.Services;
using Microsoft.AspNetCore.DataProtection;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddControllers();
builder.Services.AddOpenApi();

// Share Data Protection key ring with AIMS.Web.Ui so encrypted AI API keys work across both apps.
// Both projects default to ../private/keys relative to ContentRootPath (matching MonsterASP.NET layout).
var dataProtectionKeysPath = builder.Configuration["DataProtection:KeysPath"];
if (string.IsNullOrWhiteSpace(dataProtectionKeysPath))
{
    dataProtectionKeysPath = Path.GetFullPath(
        Path.Combine(
            builder.Environment.ContentRootPath,
            "..",
            "private",
            "keys"));
}
Directory.CreateDirectory(dataProtectionKeysPath);
builder.Services.AddDataProtection()
    .SetApplicationName("SmartStock.AIMS")
    .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeysPath));

// AIMS DataAccess + Facade + ApplicationDbContext
builder.Services.AddAIMSFacade(builder.Configuration);

// AI Assistant API integration (read-only, warehouse-scoped tools)
builder.Services.Configure<AiAssistantOptions>(
    builder.Configuration.GetSection(AiAssistantOptions.SectionName));
builder.Services.AddSingleton<AiApiKeyProtector>();
builder.Services.AddHttpClient("AiAssistant");
builder.Services.AddScoped<IAiInventoryDataToolService, AiInventoryDataToolService>();
builder.Services.AddScoped<IAiAssistantService, AiAssistantService>();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseHttpsRedirection();

app.UseAuthorization();

app.MapControllers();

app.Run();
