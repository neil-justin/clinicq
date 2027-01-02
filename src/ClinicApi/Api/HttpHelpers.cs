using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using ClinicApi.Security;

namespace ClinicApi.Api;

internal static class HttpHelpers
{
    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    internal static IResult Problem(int status, string code, string detail) =>
        Results.Problem(
            statusCode: status,
            title: code.Replace('_', ' '),
            detail: detail,
            extensions: new Dictionary<string, object?> { ["code"] = code });

    internal static Guid? PatientId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirst(ClinicAuth.PatientIdClaim)?.Value, out var id) ? id : null;

    internal static bool CanAccessClinicOperations(ClaimsPrincipal user) =>
        ClinicAuth.HasCapability(user, ClinicAuth.ClinicOperationsPolicy);

    internal static bool TryParseDate(string value, out DateOnly date) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    internal static bool TryParseOptionalGuid(string value, out Guid? id)
    {
        id = null;
        if (string.IsNullOrWhiteSpace(value))
            return true;
        if (!Guid.TryParse(value, out var parsed))
            return false;

        id = parsed;
        return true;
    }

    internal static bool TryParsePage(string value, int fallback, out int page)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            page = fallback;
            return true;
        }

        return int.TryParse(value, out page) && page >= 1;
    }

    internal static bool TryParsePagination(
        HttpRequest request, out int page, out int pageSize, int defaultPageSize = 20)
    {
        page = 1;
        pageSize = defaultPageSize;
        return TryParsePage(request.Query["page"].ToString(), 1, out page) &&
               TryParsePage(request.Query["pageSize"].ToString(), defaultPageSize, out pageSize) &&
               pageSize <= 100 &&
               (long)(page - 1) * pageSize <= int.MaxValue;
    }

    internal static bool TryParseMinVersion(string value, out long minVersion)
    {
        minVersion = 0;
        return string.IsNullOrWhiteSpace(value) ||
               (long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out minVersion) &&
                minVersion >= 0);
    }

    internal static bool IsNotModified(string ifNoneMatch, string etag)
    {
        if (string.IsNullOrWhiteSpace(ifNoneMatch))
            return false;
        return ifNoneMatch.Split(',')
            .Select(tag => tag.Trim())
            .Any(tag => tag == "*" || tag == etag);
    }

    internal static string FormatETag(long version) => $"\"{version.ToString(CultureInfo.InvariantCulture)}\"";

    internal static bool TryParseIfMatch(string value, out long version)
    {
        version = 0;
        var tag = value.Split(',')[0].Trim();
        if (tag.StartsWith("W/", StringComparison.OrdinalIgnoreCase))
            return false;
        if (tag.StartsWith('"') && tag.EndsWith('"'))
            tag = tag[1..^1];
        return long.TryParse(tag, NumberStyles.None, CultureInfo.InvariantCulture, out version) && version > 0;
    }
}
