using System.Text.RegularExpressions;

namespace Toolshed.Tests.Unit;

/// <summary>Conventions from ARCHITECTURE.md that a compiler can't enforce, checked over the server's source.</summary>
public class ConventionTests
{
    private static readonly string Source = FindSource();

    private static string FindSource()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "src", "Toolshed");
            if (Directory.Exists(candidate)) return candidate;
        }
        throw new InvalidOperationException("src/Toolshed not found above the test assembly.");
    }

    private static IEnumerable<(string File, int Line, string Text)> Matches(string pattern, Func<string, bool> include) => // include gets the path relative to src/Toolshed
        Directory.EnumerateFiles(Source, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && include(Path.GetRelativePath(Source, file)))
            .SelectMany(file => File.ReadLines(file).Select((text, i) => (File: Path.GetRelativePath(Source, file), Line: i + 1, Text: text)))
            .Where(line => Regex.IsMatch(line.Text, pattern) && !line.Text.TrimStart().StartsWith("///"));

    // Feature code: everything outside Infrastructure/ (the readers, checks and unit of work live there) and the test hooks.
    private static bool IsFeatureCode(string file) =>
        !file.StartsWith("Infrastructure" + Path.DirectorySeparatorChar) && !file.StartsWith("Testing" + Path.DirectorySeparatorChar)
        && file != "Program.cs";

    [Fact]
    public void Feature_code_reads_request_json_strings_only_through_the_json_readers()
    {
        // These throw for an escaped unpaired surrogate; BodyReader and JsonBody.TryGetStorableString don't. A regex can't
        // see types, so JsonElement.ToString() would slip through: use the readers.
        var offenders = Matches(@"\.GetString\(|\.GetRawText\(|\.Deserialize<|JsonSerializer\.Deserialize", IsFeatureCode);

        Assert.Empty(offenders);
    }

    [Fact]
    public void Feature_code_applies_gen8_checks_only_through_RequestChecks()
    {
        var offenders = Matches(@"\.(RequireRole|EnsureNotSuspended|RequireVisible)\(|ETags\.RequireIfMatch\(", IsFeatureCode);

        Assert.Empty(offenders);
    }

    [Fact]
    public void Feature_code_never_opens_connections_or_ends_transactions()
    {
        // RequestDb owns the connection; RequestTransactionFilter commits or rolls back.
        var offenders = Matches(
            @"\.(CommitAsync|RollbackAsync|BeginTransactionAsync|BeginTransaction|OpenConnectionAsync|OpenConnection|CreateConnection)\(",
            IsFeatureCode);

        Assert.Empty(offenders);
    }
}
