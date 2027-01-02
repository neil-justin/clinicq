using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.OpenApi;

namespace ClinicApi.Api;

/// <summary>Declares bearer auth, operation ids, query parameters and shared error metadata in the generated OpenAPI contract.</summary>
public static class OpenApiContract
{
    private static readonly string[] PagedGetPaths =
    [
        "/v1/bookings",
        "/v1/waitlist",
        "/v1/payments",
        "/v1/staff/slots",
        "/v1/bookings/archive/jobs",
        "/v1/outbox/dead-letters",
        "/v1/payments/webhooks/dead-letters",
        "/v1/payments/cancellation-intents",
    ];

    private static readonly string[] StaffPagedGetPaths =
    [
        "/v1/staff/accounts",
        "/v1/staff/invitations",
    ];

    public static IServiceCollection AddClinicOpenApi(this IServiceCollection services)
    {
        services.AddOpenApi(options =>
        {
            options.AddDocumentTransformer((document, _, _) =>
            {
                document.Components ??= new OpenApiComponents();
                document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
                document.Components.SecuritySchemes["Bearer"] = new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.Http,
                    Scheme = "bearer",
                    BearerFormat = "JWT",
                    Description = "Patient, staff, or admin token from POST /v1/auth/token.",
                };
                if (document.Components.Schemas is { } schemas &&
                    schemas.TryGetValue("ProblemDetails", out var problemSchema) &&
                    problemSchema is OpenApiSchema problem)
                {
                    problem.Properties ??= new Dictionary<string, IOpenApiSchema>();
                    problem.Properties["code"] = new OpenApiSchema
                    {
                        Type = JsonSchemaType.String | JsonSchemaType.Null,
                    };
                }
                return Task.CompletedTask;
            });

            options.AddOperationTransformer((operation, context, _) =>
            {
                if (context.Description.ActionDescriptor.EndpointMetadata.OfType<IAuthorizeData>().Any())
                {
                    operation.Security ??= new List<OpenApiSecurityRequirement>();
                    operation.Security.Add(new OpenApiSecurityRequirement
                    {
                        [new OpenApiSecuritySchemeReference("Bearer", context.Document)] = new List<string>(),
                    });
                }

                var relativePath = context.Description.RelativePath ?? "";
                var path = NormalizePath(relativePath);
                var method = context.Description.HttpMethod ?? "";
                operation.OperationId ??= BuildOperationId(method, path);
                AddQueryParameters(operation, method, path);

                var isIdempotentPost =
                    string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase) &&
                    (path.EndsWith("/v1/bookings", StringComparison.OrdinalIgnoreCase) ||
                     path.EndsWith("/v1/payments/checkout", StringComparison.OrdinalIgnoreCase) ||
                     path.EndsWith("/refunds", StringComparison.OrdinalIgnoreCase));
                if (isIdempotentPost)
                {
                    AddParameter(operation, HeaderParameter("Idempotency-Key", required: true, "string", null));
                }

                if (string.Equals(method, "PATCH", StringComparison.OrdinalIgnoreCase) &&
                    path.Contains("/v1/bookings/{id}", StringComparison.OrdinalIgnoreCase))
                {
                    AddParameter(operation, HeaderParameter("If-Match", required: true, "string", null));
                }

                return Task.CompletedTask;
            });
        });

        return services;
    }

    private static string NormalizePath(string relativePath)
    {
        var segments = relativePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        return "/" + string.Join('/', segments.Select(NormalizeSegment));
    }

    private static string NormalizeSegment(string segment)
    {
        if (!segment.StartsWith('{') || !segment.EndsWith('}'))
            return segment;
        var name = segment[1..^1].Split(':', '?')[0];
        return "{" + name + "}";
    }

    private static void AddQueryParameters(OpenApiOperation operation, string method, string path)
    {
        if (!string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase))
            return;

        if (string.Equals(path, "/v1/slots", StringComparison.OrdinalIgnoreCase))
        {
            AddParameter(operation, QueryParameter("date", required: true, "string", "date"));
            AddParameter(operation, QueryParameter("doctorId", required: false, "string", "uuid"));
            AddParameter(operation, QueryParameter("page", required: false, "integer", "int32", 1, null, 1));
            AddParameter(operation, QueryParameter("pageSize", required: false, "integer", "int32", 1, 100, 20));
            AddParameter(operation, QueryParameter("minVersion", required: false, "integer", "int64", 0, null, null));
            AddParameter(operation, HeaderParameter("If-None-Match", required: false, "string", null));
            operation.Responses ??= new OpenApiResponses();
            operation.Responses.TryAdd("304", new OpenApiResponse { Description = "Not Modified" });
            return;
        }

        if (PagedGetPaths.Contains(path, StringComparer.OrdinalIgnoreCase) ||
            StaffPagedGetPaths.Contains(path, StringComparer.OrdinalIgnoreCase))
        {
            var defaultPageSize = StaffPagedGetPaths.Contains(path, StringComparer.OrdinalIgnoreCase) ? 10 : 20;
            AddParameter(operation, QueryParameter("page", required: false, "integer", "int32", 1, null, 1));
            AddParameter(operation, QueryParameter("pageSize", required: false, "integer", "int32", 1, 100, defaultPageSize));
        }
    }

    private static void AddParameter(OpenApiOperation operation, IOpenApiParameter parameter)
    {
        operation.Parameters ??= new List<IOpenApiParameter>();
        if (operation.Parameters.Any(existing =>
                string.Equals(existing.Name, parameter.Name, StringComparison.OrdinalIgnoreCase) &&
                existing.In == parameter.In))
            return;
        operation.Parameters.Add(parameter);
    }

    private static OpenApiParameter QueryParameter(
        string name,
        bool required,
        string type,
        string? format,
        long? minimum = null,
        long? maximum = null,
        long? defaultValue = null) =>
        new()
        {
            Name = name,
            In = ParameterLocation.Query,
            Required = required,
            Schema = ParameterSchema(type, format, minimum, maximum, defaultValue),
        };

    private static OpenApiParameter HeaderParameter(string name, bool required, string type, string? format) =>
        new()
        {
            Name = name,
            In = ParameterLocation.Header,
            Required = required,
            Schema = ParameterSchema(type, format, null, null, null),
        };

    private static OpenApiSchema ParameterSchema(
        string type,
        string? format,
        long? minimum,
        long? maximum,
        long? defaultValue)
    {
        var schema = new OpenApiSchema
        {
            Type = type switch
            {
                "integer" => JsonSchemaType.Integer,
                _ => JsonSchemaType.String,
            },
            Format = format,
        };
        if (minimum is { } min) schema.Minimum = min.ToString(CultureInfo.InvariantCulture);
        if (maximum is { } max) schema.Maximum = max.ToString(CultureInfo.InvariantCulture);
        if (defaultValue is { } value) schema.Default = value;
        return schema;
    }

    private static string BuildOperationId(string method, string path)
    {
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries).Skip(1);
        var builder = new System.Text.StringBuilder(method.ToLowerInvariant());
        foreach (var segment in segments)
        {
            if (segment.StartsWith('{') && segment.EndsWith('}'))
            {
                builder.Append("By").Append(Capitalize(segment[1..^1]));
            }
            else
            {
                foreach (var part in segment.Split('-', StringSplitOptions.RemoveEmptyEntries))
                    builder.Append(Capitalize(part));
            }
        }
        return builder.ToString();
    }

    private static string Capitalize(string value) =>
        value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..];
}
