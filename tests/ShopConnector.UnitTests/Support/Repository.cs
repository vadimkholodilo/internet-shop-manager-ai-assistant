namespace ShopConnector.UnitTests;

internal static class Repository
{
    /// <summary>The directory that holds InternetShop.slnx, found by walking up from the test binaries.</summary>
    public static string Root { get; } = Find();

    /// <summary>The schema script the connector applies at start-up.</summary>
    public static string SchemaScript => Path.Combine(Root, "src", "ShopConnector", "Persistence", "Schema", "schema.sql");

    /// <summary>A file in the contracts/ directory.</summary>
    public static string Contract(string name) => Path.Combine(Root, "contracts", name);

    private static string Find()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "InternetShop.slnx")))
        {
            directory = directory.Parent;
        }
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found");
    }
}
