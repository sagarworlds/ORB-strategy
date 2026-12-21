using System.Xml.Linq;

namespace OrbBot.Adapters.ContractTests;

/// <summary>
/// Enforces the dependency rule (spec section 4.1) and the no-broker-leakage rule (spec section 2)
/// by reading the project files. Reading project files, rather than compiled assemblies, keeps the
/// check valid even before a project contains code, because the compiler drops unused references.
/// Shared adapter contract suites (tests 30-33) are added to this project from Phase 2.
/// </summary>
public sealed class ProjectGraphTests
{
    private static readonly string[] BrokerMarkers = ["fyers", "dhan", "zerodha", "kite", "upstox", "angel"];

    /// <summary>Projects each source project may reference. Hosts (Worker, Cli) are the composition roots and may reference anything.</summary>
    private static readonly Dictionary<string, string[]> AllowedProjectReferences = new()
    {
        ["OrbBot.Core"] = [],
        ["OrbBot.Application"] = ["OrbBot.Core"],
        ["OrbBot.Infrastructure"] = ["OrbBot.Core", "OrbBot.Application"],
        ["OrbBot.Adapters.Fyers"] = ["OrbBot.Core"],
        ["OrbBot.Adapters.Dhan"] = ["OrbBot.Core"],
        ["OrbBot.Adapters.Paper"] = ["OrbBot.Core"],
        ["OrbBot.Adapters.Csv"] = ["OrbBot.Core"],
        ["OrbBot.Notifications.Telegram"] = ["OrbBot.Core"],
    };

    // Composition is the wiring both hosts share, so like them it may reference anything.
    private static readonly string[] Hosts = ["OrbBot.Worker", "OrbBot.Cli", "OrbBot.Composition"];

    public static TheoryData<string> LayeredProjects()
    {
        var data = new TheoryData<string>();
        foreach (string name in AllowedProjectReferences.Keys)
        {
            data.Add(name);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(LayeredProjects))]
    public void Project_references_only_what_the_dependency_rule_allows(string project)
    {
        string[] references = ReadProjectReferences(project);

        string[] offenders = references.Except(AllowedProjectReferences[project]).ToArray();

        Assert.True(offenders.Length == 0, $"{project} must not reference: {string.Join(", ", offenders)}");
    }

    [Fact]
    public void Core_has_no_package_references()
    {
        Assert.Empty(ReadPackageReferences("OrbBot.Core"));
    }

    [Theory]
    [InlineData("OrbBot.Core")]
    [InlineData("OrbBot.Application")]
    [InlineData("OrbBot.Infrastructure")]
    public void Core_layers_use_no_broker_sdk_package(string project)
    {
        string[] offenders = ReadPackageReferences(project)
            .Where(p => BrokerMarkers.Any(m => p.Contains(m, StringComparison.OrdinalIgnoreCase)))
            .ToArray();

        Assert.True(offenders.Length == 0, $"{project} must not use broker SDK packages: {string.Join(", ", offenders)}");
    }

    [Fact]
    public void Every_source_project_is_covered_by_these_rules()
    {
        string srcDir = Path.Combine(FindRepositoryRoot(), "src");
        string[] onDisk = Directory.GetDirectories(srcDir).Select(d => Path.GetFileName(d)!).Order().ToArray();
        string[] known = AllowedProjectReferences.Keys.Concat(Hosts).Order().ToArray();

        // A new project must be added to the map above, so it cannot silently bypass the dependency rule.
        Assert.Equal(known, onDisk);
    }

    private static string[] ReadProjectReferences(string project) =>
        LoadProject(project)
            .Descendants("ProjectReference")
            .Select(e => Path.GetFileNameWithoutExtension((string?)e.Attribute("Include") ?? string.Empty))
            .ToArray();

    private static string[] ReadPackageReferences(string project) =>
        LoadProject(project)
            .Descendants("PackageReference")
            .Select(e => (string?)e.Attribute("Include") ?? string.Empty)
            .ToArray();

    private static XDocument LoadProject(string project) =>
        XDocument.Load(Path.Combine(FindRepositoryRoot(), "src", project, project + ".csproj"));

    private static string FindRepositoryRoot()
    {
        // Tests run from tests/<project>/bin/<config>/<tfm>, so walk up until the solution file appears.
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "OrbBot.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName
            ?? throw new DirectoryNotFoundException("OrbBot.sln not found above " + AppContext.BaseDirectory);
    }
}
