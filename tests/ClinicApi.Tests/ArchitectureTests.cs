using System.Text.RegularExpressions;

namespace ClinicApi.Tests;

public sealed class ArchitectureTests
{
    private static readonly Regex DomainForbiddenUsing = new(
        @"^using\s+(ClinicApi\.(Data|Platform|Api|Security|Bookings|Assistant|Waitlist|Payments|Slots|Patients)|"
        + @"Microsoft\.AspNetCore|Microsoft\.EntityFrameworkCore|Npgsql|StackExchange\.Redis)",
        RegexOptions.Multiline | RegexOptions.CultureInvariant);

    private static readonly Regex DirectClockRead = new(
        @"\bDateTime(Offset)?\.(UtcNow|Now)\b",
        RegexOptions.CultureInvariant);

    private static readonly string[] AllowedSlices =
    [
        "Api",
        "Domain",
        "Platform",
        "Data",
        "Security",
        "Catalog",
        "Slots",
        "Bookings",
        "Payments",
        "Waitlist",
        "Assistant",
        "Patients",
    ];

    private static readonly Regex RouteMapping = new(
        @"\.Map(?:Get|Post|Put|Patch|Delete)\s*\(",
        RegexOptions.CultureInvariant);

    private static readonly Regex NamespaceDeclaration = new(
        @"^namespace\s+(?<name>[A-Za-z0-9_.]+)\s*[;{]",
        RegexOptions.Multiline | RegexOptions.CultureInvariant);

    [Fact]
    public void DomainFiles_DoNotReferenceInfrastructureOrWebFrameworks()
    {
        var violations = SourceFiles("src", "ClinicApi", "Domain")
            .SelectMany(path => DomainForbiddenUsing.Matches(File.ReadAllText(path))
                .Select(match => $"{Relative(path)}: {match.Value.Trim()}"))
            .ToList();

        Assert.Empty(violations);
    }

    [Fact]
    public void ProductionCode_ReadsTheClockThroughClinicTime()
    {
        var violations = SourceFiles("src", "ClinicApi")
            .Where(path => Relative(path) != "src/ClinicApi/Domain/Shared/ClinicTime.cs")
            .SelectMany(path => DirectClockRead.Matches(File.ReadAllText(path))
                .Select(match => $"{Relative(path)}: {match.Value}"))
            .ToList();

        Assert.Empty(violations);
    }

    [Fact]
    public void LoggerTemplates_DoNotBindPatientPii()
    {
        var loggerCall = new Regex(
            "\\bLog(?:Information|Warning|Error|Debug|Critical|Trace)\\s*\\(\\s*"
            + "(?:[A-Za-z_][A-Za-z0-9_.]*\\s*,\\s*)?@?\"(?<template>[^\"]*)\"",
            RegexOptions.Singleline | RegexOptions.CultureInvariant);
        var forbidden = new Regex(
            @"\{[^}]*\b(Email|Password|PatientName|PatientEmail|Token)\b[^}]*\}",
            RegexOptions.CultureInvariant);

        var violations = SourceFiles("src", "ClinicApi")
            .SelectMany(path => loggerCall.Matches(File.ReadAllText(path))
                .Select(match => (path, template: match.Groups["template"].Value))
                .Where(call => forbidden.IsMatch(call.template))
                .Select(call => $"{Relative(call.path)}: {call.template}"))
            .ToList();

        Assert.Empty(violations);
    }

    [Fact]
    public void SourceFiles_LiveInAnAllowedSliceFolder()
    {
        var allowed = AllowedSlices.ToHashSet(StringComparer.Ordinal);
        var violations = SourceFiles("src", "ClinicApi")
            .Select(Relative)
            .Where(path => path != "src/ClinicApi/Program.cs")
            .Where(path =>
            {
                var rest = path["src/ClinicApi/".Length..];
                var slice = rest.Split('/')[0];
                return !allowed.Contains(slice);
            })
            .ToList();

        Assert.Empty(violations);
    }

    [Fact]
    public void SourceFiles_DeclareTheNamespaceOfTheirSlice()
    {
        var violations = SourceFiles("src", "ClinicApi")
            .Select(path => (path, relative: Relative(path)))
            .Where(file => file.relative != "src/ClinicApi/Program.cs")
            .SelectMany(file =>
            {
                var slice = file.relative["src/ClinicApi/".Length..].Split('/')[0];
                var expected = $"ClinicApi.{slice}";
                var declared = NamespaceDeclaration.Match(File.ReadAllText(file.path));
                if (!declared.Success)
                    return [$"{file.relative}: missing file-scoped namespace"];
                var actual = declared.Groups["name"].Value;
                var matches = actual == expected || actual.StartsWith(expected + ".", StringComparison.Ordinal);
                return matches ? Array.Empty<string>() : [$"{file.relative}: namespace {actual}, expected {expected}"];
            })
            .ToList();

        Assert.Empty(violations);
    }

    [Fact]
    public void RouteMapping_LivesInSliceEndpointFiles()
    {
        var violations = SourceFiles("src", "ClinicApi")
            .Select(path => (path, relative: Relative(path)))
            .Where(file => RouteMapping.IsMatch(File.ReadAllText(file.path)))
            .Where(file =>
                !file.relative.EndsWith("Endpoints.cs", StringComparison.Ordinal)
                || file.relative.StartsWith("src/ClinicApi/Api/", StringComparison.Ordinal))
            .Select(file => file.relative)
            .ToList();

        Assert.Empty(violations);
    }

    private static IEnumerable<string> SourceFiles(params string[] parts)
    {
        var root = Path.Combine(RepoRoot(), Path.Combine(parts));
        return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
    }

    private static string Relative(string path) =>
        Path.GetRelativePath(RepoRoot(), path).Replace(Path.DirectorySeparatorChar, '/');

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ClinicBooking.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
