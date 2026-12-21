namespace OrbBot.Infrastructure.Tests;

/// <summary>Finds files in the repository from the test output folder.</summary>
internal static class RepoPaths
{
    public static string Root()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "OrbBot.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException("OrbBot.sln not found above " + AppContext.BaseDirectory);
    }

    public static string Of(string relative) => Path.Combine(Root(), relative);
}
