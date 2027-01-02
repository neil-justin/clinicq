using System.Text;
using System.Text.Json;
using ClinicApi.Data;
using ClinicApi.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Pgvector.EntityFrameworkCore;

namespace ClinicApi.Security;

/// <summary>Runs the one-time operator bootstrap that creates a verified admin through the app's own data model and password hasher.</summary>
public static class AdminBootstrap
{
    public const string CommandFlag = "--bootstrap-admin";
    private static readonly string[] Environments = ["local", "staging", "production"];

    public static bool IsCommand(string[] args) =>
        args.Contains(CommandFlag, StringComparer.Ordinal);

    public static AdminBootstrapOptions ParseOptions(string[] args)
    {
        string? environment = null;
        var apply = false;
        var confirmProduction = false;
        var sawCommand = false;
        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case CommandFlag:
                    sawCommand = true;
                    break;
                case "--environment":
                    if (index + 1 >= args.Length)
                        throw new AdminBootstrapUsageException("--environment requires a value");
                    environment = args[++index];
                    break;
                case "--apply":
                    apply = true;
                    break;
                case "--confirm-production":
                    confirmProduction = true;
                    break;
                default:
                    throw new AdminBootstrapUsageException($"unknown argument: {args[index]}");
            }
        }

        if (!sawCommand)
            throw new AdminBootstrapUsageException($"missing {CommandFlag}");
        if (environment is null || !Environments.Contains(environment, StringComparer.Ordinal))
            throw new AdminBootstrapUsageException("--environment must be local, staging or production");
        return new AdminBootstrapOptions(environment, apply, confirmProduction);
    }

    public static string NormalizeDatabaseUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            throw new AdminBootstrapException("set ADMIN_DATABASE_URL to the target database owner connection string");
        try
        {
            var normalized = ClinicConnectionString.Normalize(raw.Trim());
            var builder = new NpgsqlConnectionStringBuilder(normalized);
            if (string.IsNullOrWhiteSpace(builder.Host) || string.IsNullOrWhiteSpace(builder.Database))
                throw new AdminBootstrapException("ADMIN_DATABASE_URL must be a valid postgres connection string");
            return normalized;
        }
        catch (Exception ex) when (ex is UriFormatException or ArgumentException or FormatException)
        {
            throw new AdminBootstrapException("ADMIN_DATABASE_URL must be a valid postgres connection string");
        }
    }

    public static bool IsLocalDatabase(string normalizedConnectionString)
    {
        try
        {
            var host = new NpgsqlConnectionStringBuilder(normalizedConnectionString).Host?.Trim() ?? "";
            return host is "localhost" or "127.0.0.1" or "::1";
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            return false;
        }
    }

    public static string NormalizeEmail(string? input)
    {
        if (!AccountEndpoints.TryNormalizeEmail(input, out var email))
            throw new AdminBootstrapException("provide a valid admin email");
        return email;
    }

    public static void EnsureValidPassword(string? password)
    {
        if (string.IsNullOrWhiteSpace(password) ||
            password.Length < AccountEndpoints.MinimumPasswordLength ||
            password.Length > AccountEndpoints.MaximumPasswordLength)
        {
            throw new AdminBootstrapException(
                $"password must be between {AccountEndpoints.MinimumPasswordLength} and {AccountEndpoints.MaximumPasswordLength} characters");
        }
    }

    public static async Task<bool> EmailExistsAsync(
        ClinicDbContext db,
        string email,
        CancellationToken ct = default) =>
        await db.Users.AsNoTracking().AnyAsync(user => user.Email == email, ct);

    public static async Task<Guid> CreateAdminAsync(
        ClinicDbContext db,
        string? emailInput,
        string? password,
        string environment,
        TimeProvider? timeProvider = null,
        CancellationToken ct = default)
    {
        var email = NormalizeEmail(emailInput);
        EnsureValidPassword(password);
        if (await EmailExistsAsync(db, email, ct))
            throw new AdminBootstrapException("an account with that email already exists");

        var now = (timeProvider ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var userId = ClinicId.New();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        db.Users.Add(new ClinicUser(
            userId,
            email,
            ClinicAuth.AdminRole,
            null,
            PasswordHasher.Hash(password!))
        {
            EmailVerifiedAtUtc = now,
        });
        AuditTrail.AddSystem(
            db,
            null,
            now,
            "system",
            "admin.bootstrap_created",
            "ClinicUser",
            userId,
            null,
            new { environment });
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException ex)
            when (ex.InnerException is PostgresException { SqlState: "23505" } violation &&
                  violation.ConstraintName == "IX_Users_Email")
        {
            throw new AdminBootstrapException("an account with that email already exists");
        }
        return userId;
    }

    public static async Task<int> RunAsync(string[] args)
    {
        return await RunAsync(args, Console.In, Console.Out, Console.Error);
    }

    public static async Task<int> RunAsync(
        string[] args,
        TextReader input,
        TextWriter output,
        TextWriter error,
        Func<string, string?>? getEnvironment = null,
        Func<string>? readPassword = null,
        CancellationToken ct = default)
    {
        getEnvironment ??= Environment.GetEnvironmentVariable;
        readPassword ??= ReadHiddenPassword;
        try
        {
            var options = ParseOptions(args);
            if (options.Apply && options.Environment == "production" && !options.ConfirmProduction)
                throw new AdminBootstrapException("production admin creation requires --confirm-production");

            var databaseUrl = NormalizeDatabaseUrl(getEnvironment("ADMIN_DATABASE_URL"));
            if (options.Apply && options.Environment == "local" && !IsLocalDatabase(databaseUrl))
                throw new AdminBootstrapException(
                    "local admin creation only allows localhost; pass the correct --environment explicitly");

            output.Write("Admin email: ");
            var emailInput = input.ReadLine();
            var email = NormalizeEmail(emailInput);

            var contextOptions = new DbContextOptionsBuilder<ClinicDbContext>()
                .UseNpgsql(databaseUrl, npgsql => npgsql.UseVector())
                .Options;
            await using var db = new ClinicDbContext(contextOptions);
            try
            {
                if (await EmailExistsAsync(db, email, ct))
                    throw new AdminBootstrapException("an account with that email already exists");
                if (!options.Apply)
                {
                    output.WriteLine(JsonSerializer.Serialize(
                        new { mode = "dry-run", environment = options.Environment, emailExists = false }));
                    return 0;
                }

                var password = readPassword();
                var confirm = readPassword();
                if (password != confirm)
                    throw new AdminBootstrapException("passwords do not match");
                EnsureValidPassword(password);
                await CreateAdminAsync(db, email, password, options.Environment, ct: ct);
                output.WriteLine(JsonSerializer.Serialize(
                    new { mode = "created", environment = options.Environment, role = ClinicAuth.AdminRole }));
                return 0;
            }
            catch (Exception ex) when (ex is not AdminBootstrapException && ex is not OperationCanceledException)
            {
                throw new AdminBootstrapException("could not reach the database or create the admin account; check ADMIN_DATABASE_URL and database access");
            }
        }
        catch (AdminBootstrapUsageException ex)
        {
            error.WriteLine($"error: {ex.Message}");
            return 2;
        }
        catch (AdminBootstrapException ex)
        {
            error.WriteLine($"error: {ex.Message}");
            return 1;
        }
    }

    private static string ReadHiddenPassword()
    {
        if (Console.IsInputRedirected)
            return Console.ReadLine() ?? "";
        var password = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                Console.WriteLine();
                return password.ToString();
            }
            if (key.Key == ConsoleKey.Backspace)
            {
                if (password.Length > 0) password.Length--;
                continue;
            }
            if (!char.IsControl(key.KeyChar)) password.Append(key.KeyChar);
        }
    }
}

public sealed record AdminBootstrapOptions(string Environment, bool Apply, bool ConfirmProduction);

public sealed class AdminBootstrapException(string message) : Exception(message);

public sealed class AdminBootstrapUsageException(string message) : Exception(message);
