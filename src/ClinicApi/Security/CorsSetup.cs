using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ClinicApi.Security;

/// <summary>Allows configured browser origins to call the API and read version/cache headers.</summary>
public static class CorsSetup
{
    public const string PolicyName = "clinicq-web";
    public const string DefaultOrigins = "http://localhost:4200";

    public static string[] ParseOrigins(string? configured) =>
        (string.IsNullOrWhiteSpace(configured) ? DefaultOrigins : configured)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(origin => origin.TrimEnd('/'))
            .Where(origin => Uri.TryCreate(origin, UriKind.Absolute, out var uri) &&
                uri.Scheme is "http" or "https")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    public static IServiceCollection AddClinicCors(this IServiceCollection services, IConfiguration configuration)
    {
        var origins = ParseOrigins(configuration["Web:AllowedOrigins"]);
        services.AddCors(options => options.AddPolicy(PolicyName, policy =>
        {
            if (origins.Length > 0)
            {
                policy.WithOrigins(origins)
                    .AllowAnyHeader()
                    .AllowAnyMethod()
                    .WithExposedHeaders("ETag", "X-Slot-Version", "X-Cache", "Retry-After", "Deprecation", "Sunset");
            }
        }));
        return services;
    }
}
