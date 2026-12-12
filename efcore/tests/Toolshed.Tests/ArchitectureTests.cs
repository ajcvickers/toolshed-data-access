using System.Text.RegularExpressions;

namespace Toolshed.Tests;

/// <summary>
/// Rules about where things are done, checked against the source so that new code follows them:
/// each one names the single place that owns a concern.
/// </summary>
public class ArchitectureTests
{
    private static readonly string Root = FindRepositoryRoot();

    [Fact]
    public void Handlers_leave_GEN_8_steps_3_to_5_to_the_request_pipeline()
    {
        // Steps 3–5 are declared per endpoint (.Access) and run by RequestPipeline, in GEN-8 order.
        var offenders = Find("src/Toolshed.Api/Features",
            @"Problems\.(NotFound|Forbidden|MemberSuspended)\(\)|\.CanSee\(|\.IsSuspended\b");
        Assert.Empty(offenders);
    }

    [Fact]
    public void Handlers_start_transactions_with_BeginWorkAsync()
    {
        // BeginWorkAsync joins the idempotency filter's transaction; a transaction of its own would commit early.
        Assert.Empty(Find("src/Toolshed.Api/Features", @"Database\.BeginTransaction"));
        Assert.NotEmpty(Find("src/Toolshed.Api/Features", @"BeginWorkAsync")); // the scan does see the handlers
    }

    [Fact]
    public void Versions_are_bumped_only_by_the_VersionBumper()
    {
        var offenders = Find("src/Toolshed.Api", @"\bVersion\s*(\+\+|\+=|=\s)")
            .Where(o => !o.StartsWith("src/Toolshed.Api/Data/Versioning.cs", StringComparison.Ordinal)
                        && !o.StartsWith("src/Toolshed.Api/Data/Migrations/", StringComparison.Ordinal));
        Assert.Empty(offenders);
    }

    [Fact]
    public void Idempotency_is_declared_not_handled()
    {
        // WithIdempotency() is the whole opt-in: the filter owns the header, including its validation error.
        Assert.Empty(Find("src/Toolshed.Api/Features", @"Idempotency\.(HeaderName|InvalidKeyMessage)|IdempotencyFilter"));
    }

    [Fact]
    public void Nothing_drops_a_database()
    {
        // Dropping a database on the development server is slow and can hold up other connections (v0.9 C-12):
        // scratch databases are reused and emptied instead (ScratchDatabase, scripts/scratch-db.sh).
        const string dropDatabase = @"(?i)\bDROP\s+DATABASE\b|EnsureDeleted";
        var offenders = Find("src", dropDatabase).Concat(Find("tests", dropDatabase))
            .Concat(Find("scripts", dropDatabase, "*.sh")).Concat(Find(".", dropDatabase, "*.sh", SearchOption.TopDirectoryOnly))
            .Where(o => !o.StartsWith("tests/Toolshed.Tests/ArchitectureTests.cs", StringComparison.Ordinal));
        Assert.Empty(offenders);
        Assert.NotEmpty(Find("scripts", @"scratch_db", "*.sh")); // the scan does see the scripts
    }

    /// <summary>Lines (as "path:line: text") in files under the directory that match the pattern.</summary>
    private static List<string> Find(string directory, string pattern, string files = "*.cs",
        SearchOption search = SearchOption.AllDirectories)
    {
        var regex = new Regex(pattern);
        return Directory.EnumerateFiles(Path.Combine(Root, directory), files, search)
            .Where(path => !path.Contains("/bin/", StringComparison.Ordinal) && !path.Contains("/obj/", StringComparison.Ordinal))
            .SelectMany(path => File.ReadLines(path).Select((text, i) => (path, line: i + 1, text)))
            .Where(x => regex.IsMatch(x.text) && !x.text.TrimStart().StartsWith("//", StringComparison.Ordinal))
            .Select(x => $"{Path.GetRelativePath(Root, x.path)}:{x.line}: {x.text.Trim()}")
            .ToList();
    }

    private static string FindRepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Toolshed.slnx"))) return dir.FullName;
        }
        throw new InvalidOperationException("Toolshed.slnx not found above the test binaries.");
    }
}
