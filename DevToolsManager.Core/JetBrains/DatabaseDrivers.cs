namespace DevToolsManager.Core.JetBrains;

/// <summary>
/// A JDBC driver of the JetBrains database tools (DataGrip, the Database tool window of IntelliJ
/// IDEA Ultimate, Rider, WebStorm): the driver id the IDE configures and the driver artifact it
/// downloads (as named in the IDE's bundled <c>database-artifacts.xml</c>).
/// </summary>
public sealed record DatabaseDriver(string Name, string DisplayName, string DriverId, string ArtifactId);

public static class DatabaseDrivers
{
    public static IReadOnlyList<DatabaseDriver> All { get; } =
    [
        new("postgresql", "PostgreSQL", "postgresql", "PostgreSQL"),
        new("sqlite", "SQLite", "sqlite.xerial", "Xerial SQLiteJDBC"),
        new("mongodb", "MongoDB", "mongo.4", "MongoDB"),
        new("oracle", "Oracle", "oracle.19", "Oracle"),
        new("mysql", "MySQL", "mysql.8", "MySQL ConnectorJ"),
        new("mariadb", "MariaDB", "mariadb", "MariaDB Connector J"),
        new("sqlserver", "SQL Server", "sqlserver.ms", "SQL Server"),
        new("h2", "H2", "h2.unified", "H2"),
    ];

    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["postgres"] = "postgresql",
        ["pg"] = "postgresql",
        ["mongo"] = "mongodb",
        ["mssql"] = "sqlserver",
        ["sql-server"] = "sqlserver",
    };

    public static DatabaseDriver? Find(string name)
    {
        var key = Aliases.TryGetValue(name, out var alias) ? alias : name;

        return All.FirstOrDefault(d => string.Equals(d.Name, key, StringComparison.OrdinalIgnoreCase));
    }

    public static string Names => string.Join(", ", All.Select(d => d.Name));
}
