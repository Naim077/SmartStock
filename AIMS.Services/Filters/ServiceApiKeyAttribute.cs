using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace AIMS.Services.Filters;

/// <summary>
/// Validates the X-Service-Key header when ServiceAuth:ApiKey is configured.
/// Left open on localhost when ServiceAuth:ApiKey is blank for easy local development.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class ServiceApiKeyAttribute : Attribute, IAsyncActionFilter
{
    public const string HeaderName = "X-Service-Key";

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var configuration = context.HttpContext.RequestServices.GetRequiredService<IConfiguration>();
        var configuredKey = configuration["ServiceAuth:ApiKey"];

        if (!string.IsNullOrWhiteSpace(configuredKey))
        {
            if (!context.HttpContext.Request.Headers.TryGetValue(HeaderName, out var providedValues) ||
                providedValues.Count == 0)
            {
                context.Result = new UnauthorizedObjectResult(new
                {
                    errorMessage = $"Missing required {HeaderName} header."
                });
                return;
            }

            var expectedBytes = Encoding.UTF8.GetBytes(configuredKey.Trim());
            var actualBytes = Encoding.UTF8.GetBytes(providedValues.ToString().Trim());

            if (expectedBytes.Length != actualBytes.Length ||
                !CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes))
            {
                context.Result = new UnauthorizedObjectResult(new
                {
                    errorMessage = "Invalid service API key."
                });
                return;
            }
        }

        await next();
    }
}
