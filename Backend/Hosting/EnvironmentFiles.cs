using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;

namespace GamingCafe.Api.Hosting;

/// <summary>Explicitly selected deployment configuration; never changes process environment variables.</summary>
internal static partial class EnvironmentFiles
{
    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.CultureInvariant)]
    private static partial Regex KeyPattern();

    internal static IDictionary<string, string?> Read(string directory, string environment)
    {
        if (!Path.IsPathFullyQualified(directory) || !Directory.Exists(directory))
            throw new InvalidOperationException("GCMS_CONFIG_DIR must be an existing absolute directory.");
        if (!Regex.IsMatch(environment, "^[A-Za-z0-9_-]+$", RegexOptions.CultureInvariant))
            throw new InvalidOperationException("The application environment contains invalid characters.");

        var suffix = environment.ToLowerInvariant();
        return ReadFiles(new[] { Path.Combine(directory, ".env"), Path.Combine(directory, $".env.{suffix}"),
            Path.Combine(directory, "Backend", ".env"), Path.Combine(directory, "Backend", $".env.{suffix}") }, environment);
    }

    /// <summary>
    /// The Backend's own <c>.env</c> and <c>.env.&lt;environment&gt;</c> in its content root: Backend\.env under VS Code and
    /// <c>dotnet run</c>, and the installed Server folder for the Windows service. Same rules as <see cref="Read"/>.
    /// </summary>
    internal static IDictionary<string, string?> ReadComponent(string contentRoot, string environment)
    {
        if (!Path.IsPathFullyQualified(contentRoot) || !Directory.Exists(contentRoot))
            throw new InvalidOperationException("The Backend content root must be an existing absolute directory.");
        if (!Regex.IsMatch(environment, "^[A-Za-z0-9_-]+$", RegexOptions.CultureInvariant))
            throw new InvalidOperationException("The application environment contains invalid characters.");
        return ReadFiles(new[] { Path.Combine(contentRoot, ".env"), Path.Combine(contentRoot, $".env.{environment.ToLowerInvariant()}") }, environment);
    }

    internal static IReadOnlyList<string> LoadedFiles(string contentRoot, string environment) =>
        new[] { Path.Combine(contentRoot, ".env"), Path.Combine(contentRoot, $".env.{environment.ToLowerInvariant()}") }.Where(File.Exists).ToArray();

    /// <summary>
    /// GCMS_ENVIRONMENT from the content root's .env, used only when no ASPNETCORE_ENVIRONMENT/DOTNET_ENVIRONMENT process
    /// variable selects the environment. Returns null when the file does not set it.
    /// </summary>
    internal static string? ReadEnvironmentName(string contentRoot)
    {
        var path = Path.Combine(contentRoot, ".env");
        if (!File.Exists(path)) return null;
        var values = Parse(File.ReadAllLines(path), path);
        if (!values.TryGetValue("GCMS_ENVIRONMENT", out var name) || string.IsNullOrWhiteSpace(name)) return null;
        if (name is not ("Development" or "Staging" or "Production"))
            throw new InvalidOperationException($"GCMS_ENVIRONMENT in {path} must be Development, Staging or Production.");
        return name;
    }

    private static IDictionary<string, string?> ReadFiles(IEnumerable<string> paths, string environment)
    {
        var merged = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            if (!File.Exists(path)) continue;
            foreach (var entry in Parse(File.ReadAllLines(path), path))
            {
                var key = entry.Key;
                if (key.Equals("ASPNETCORE_ENVIRONMENT", StringComparison.OrdinalIgnoreCase) ||
                    key.Equals("DOTNET_ENVIRONMENT", StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.Equals(entry.Value, environment, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException($"Environment in {path} does not match the selected host environment. Set ASPNETCORE_ENVIRONMENT before startup.");
                    continue;
                }
                if (environment.Equals("Production", StringComparison.OrdinalIgnoreCase) &&
                    (key.StartsWith("ConnectionStrings__", StringComparison.OrdinalIgnoreCase) ||
                     key.Equals("Jwt__SecretKey", StringComparison.OrdinalIgnoreCase) ||
                     key.Equals("Sms__Http__ApiKey", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException($"Production database connections and JWT secrets must come from a protected configuration provider, not {path}.");
                if (key.StartsWith("VITE_", StringComparison.OrdinalIgnoreCase)) continue;
                // Certificate approval is managed by the certificate manager, not by this editable file.
                if (key.Equals("LanTls__Thumbprint", StringComparison.OrdinalIgnoreCase) ||
                    key.Equals("LanTls__Subject", StringComparison.OrdinalIgnoreCase) ||
                    key.StartsWith("Kestrel__", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Certificate identity cannot be set in {path}; use the certificate manager.");
                var configKey = key.Equals("ASPNETCORE_URLS", StringComparison.OrdinalIgnoreCase)
                    ? "urls" : key.Replace("__", ":", StringComparison.Ordinal);
                merged[configKey] = entry.Value;
            }
        }
        return merged;
    }

    internal static IDictionary<string, string?> Parse(IEnumerable<string> lines, string source)
    {
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var lineNumber = 0;
        foreach (var raw in lines)
        {
            lineNumber++;
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var split = line.IndexOf('=');
            if (split < 1) throw Error(source, lineNumber, "expected KEY=value");
            var key = line[..split].Trim();
            if (!KeyPattern().IsMatch(key)) throw Error(source, lineNumber, "invalid key");
            var value = ParseValue(line[(split + 1)..].Trim(), source, lineNumber);
            if (!values.TryAdd(key, value)) throw Error(source, lineNumber, $"duplicate key {key}");
        }
        return values;
    }

    private static string ParseValue(string value, string source, int lineNumber)
    {
        if (value.Length == 0) return "";
        if (value[0] is not ('\'' or '"'))
        {
            for (var i = 0; i < value.Length; i++)
                if (value[i] == '#' && (i == 0 || char.IsWhiteSpace(value[i - 1]))) return value[..i].TrimEnd();
            return value;
        }
        var quote = value[0];
        var result = new StringBuilder();
        for (var i = 1; i < value.Length; i++)
        {
            var c = value[i];
            if (c == quote)
            {
                var rest = value[(i + 1)..].Trim();
                if (rest.Length > 0 && rest[0] != '#') throw Error(source, lineNumber, "unexpected characters after quoted value");
                return result.ToString();
            }
            if (quote == '"' && c == '\\')
            {
                if (++i >= value.Length) throw Error(source, lineNumber, "unfinished escape");
                result.Append(value[i] switch { 'n' => '\n', 'r' => '\r', 't' => '\t', '\\' => '\\', '"' => '"', _ => throw Error(source, lineNumber, "unsupported escape") });
            }
            else result.Append(c);
        }
        throw Error(source, lineNumber, "unterminated quoted value");
    }

    private static InvalidOperationException Error(string source, int line, string message) =>
        new($"Invalid environment file {source}, line {line}: {message}.");
}
