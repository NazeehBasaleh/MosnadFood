using System.Text;
using MasnadFood.Core.Enums;

namespace MasnadFood.Api.Features.Auth;

/// <summary>
/// Explicit CLI command runner for creating the single initial administrator account without starting Kestrel
/// or accepting plaintext passwords as command-line arguments.
/// </summary>
public static class InitialAdminBootstrapRunner
{
    public const string CommandName = "bootstrap-admin";
    public const string DefaultPasswordEnvVar = "MASNADFOOD_BOOTSTRAP_ADMIN_PASSWORD";

    private static readonly HashSet<string> ForbiddenPasswordFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "--password",
        "-p",
        "--pwd",
        "--pass"
    };

    public static bool IsBootstrapCommand(string[] args) =>
        args.Length > 0 && string.Equals(args[0], CommandName, StringComparison.OrdinalIgnoreCase);

    public static async Task<int> RunAsync(
        string[] args,
        IServiceProvider rootServices,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var parsed = ParseArguments(args[1..]);
            var password = ResolveSecretPassword(parsed.PasswordEnvVar, output);

            await using var scope = rootServices.CreateAsyncScope();
            var bootstrapService = scope.ServiceProvider.GetRequiredService<InitialAdminBootstrapService>();

            var result = await bootstrapService.CreateInitialAdminAsync(
                new InitialAdminBootstrapRequest(
                    parsed.UserName,
                    parsed.FullName,
                    parsed.PhoneNumber,
                    parsed.Gender,
                    password,
                    parsed.ConfirmDatabase,
                    parsed.Email),
                cancellationToken);

            await output.WriteLineAsync(
                $"Initial administrator created successfully. UserId={result.UserId:D}, UserName={result.UserName}, Database={result.DatabaseName}, Roles=[{string.Join(", ", result.Roles)}], MustChangePassword=true");
            return 0;
        }
        catch (Exception ex)
        {
            await error.WriteLineAsync($"Bootstrap failed: {ex.Message}");
            return 1;
        }
    }

    public static ParsedBootstrapArgs ParseArguments(string[] args)
    {
        string? userName = null;
        string? fullName = null;
        string? phone = null;
        string? email = null;
        string? genderRaw = null;
        string? confirmDatabase = null;
        string passwordEnvVar = DefaultPasswordEnvVar;

        for (var i = 0; i < args.Length; i++)
        {
            var token = args[i];

            if (ForbiddenPasswordFlags.Contains(token)
                || token.StartsWith("--password=", StringComparison.OrdinalIgnoreCase)
                || token.StartsWith("--pwd=", StringComparison.OrdinalIgnoreCase)
                || token.StartsWith("-p=", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    "Plaintext passwords cannot be passed via command-line arguments. Use interactive prompt or approved secret environment variable.");
            }

            string ReadValue()
            {
                if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    throw new ArgumentException($"Missing value for option '{token}'.");
                }

                return args[++i];
            }

            switch (token)
            {
                case "--username":
                    userName = ReadValue();
                    break;
                case "--full-name":
                    fullName = ReadValue();
                    break;
                case "--phone":
                    phone = ReadValue();
                    break;
                case "--email":
                    email = ReadValue();
                    break;
                case "--gender":
                    genderRaw = ReadValue();
                    break;
                case "--confirm-database":
                    confirmDatabase = ReadValue();
                    break;
                case "--password-env":
                    passwordEnvVar = ReadValue();
                    break;
                default:
                    throw new ArgumentException($"Unrecognized option '{token}'.");
            }
        }

        if (string.IsNullOrWhiteSpace(userName))
        {
            throw new ArgumentException("Option '--username' is required.");
        }

        if (string.IsNullOrWhiteSpace(fullName))
        {
            throw new ArgumentException("Option '--full-name' is required.");
        }

        if (string.IsNullOrWhiteSpace(phone))
        {
            throw new ArgumentException("Option '--phone' is required.");
        }

        if (string.IsNullOrWhiteSpace(genderRaw) || !Enum.TryParse<Gender>(genderRaw, ignoreCase: true, out var gender) || !Enum.IsDefined(gender))
        {
            throw new ArgumentException("Option '--gender' must be 'Male' or 'Female'.");
        }

        if (string.IsNullOrWhiteSpace(confirmDatabase))
        {
            throw new ArgumentException("Option '--confirm-database' is required to verify the intended SQL Server database.");
        }

        return new ParsedBootstrapArgs(
            userName,
            fullName,
            phone,
            email,
            gender,
            confirmDatabase,
            passwordEnvVar);
    }

    private static string ResolveSecretPassword(string envVarName, TextWriter output)
    {
        var envValue = Environment.GetEnvironmentVariable(envVarName);
        if (!string.IsNullOrEmpty(envValue))
        {
            return envValue;
        }

        if (Console.IsInputRedirected)
        {
            throw new InvalidOperationException(
                $"No secret password provided. Set environment variable '{envVarName}' or run interactively.");
        }

        output.Write("Enter temporary administrator password: ");
        var first = ReadMaskedConsoleLine();
        output.WriteLine();
        output.Write("Confirm temporary administrator password: ");
        var second = ReadMaskedConsoleLine();
        output.WriteLine();

        if (!string.Equals(first, second, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Entered password and confirmation did not match.");
        }

        return first;
    }

    private static string ReadMaskedConsoleLine()
    {
        var builder = new StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                return builder.ToString();
            }

            if (key.Key == ConsoleKey.Backspace)
            {
                if (builder.Length > 0)
                {
                    builder.Length--;
                }

                continue;
            }

            if (!char.IsControl(key.KeyChar))
            {
                builder.Append(key.KeyChar);
            }
        }
    }

    public sealed record ParsedBootstrapArgs(
        string UserName,
        string FullName,
        string PhoneNumber,
        string? Email,
        Gender Gender,
        string ConfirmDatabase,
        string PasswordEnvVar);
}
