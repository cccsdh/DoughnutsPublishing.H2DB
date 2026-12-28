using System.Data.Common;
using System.Globalization;

namespace DoughnutsPublishing.H2DB.Data;

/// <summary>
/// A connection string: the driver's settings (see <see cref="H2ConnectionOptions"/>) plus <c>Pooling</c> (default true) and
/// <c>Max Pool Size</c> (default 100). JDBC URLs are not supported here; use the driver's own names.
/// </summary>
public sealed class H2DbConnectionStringBuilder : DbConnectionStringBuilder
{
    public H2DbConnectionStringBuilder() { }
    public H2DbConnectionStringBuilder(string? connectionString) => ConnectionString = connectionString ?? string.Empty;

    public string Server { get => Get("Server") ?? "localhost"; set => this["Server"] = value; }
    public int Port { get => int.Parse(Get("Port") ?? "9092", CultureInfo.InvariantCulture); set => this["Port"] = value; }
    public string Database { get => Get("Database") ?? string.Empty; set => this["Database"] = value; }
    public string User { get => Get("User") ?? string.Empty; set => this["User"] = value; }
    public string Password { get => Get("Password") ?? string.Empty; set => this["Password"] = value; }
    /// <summary>Create the database when it does not exist. The server must allow it too.</summary>
    public bool Create { get => bool.Parse(Get("Create") ?? "false"); set => this["Create"] = value; }
    public bool Pooling { get => bool.Parse(Get("Pooling") ?? "true"); set => this["Pooling"] = value; }
    public int MaxPoolSize { get => int.Parse(Get("Max Pool Size") ?? Get("MaxPoolSize") ?? "100", CultureInfo.InvariantCulture); set => this["Max Pool Size"] = value; }

    private string? Get(string key) => TryGetValue(key, out var v) ? Convert.ToString(v, CultureInfo.InvariantCulture) : null;

    /// <summary>The settings for the driver, which would pass the pooling ones on to the server.</summary>
    internal H2ConnectionOptions ToOptions()
    {
        var driver = new DbConnectionStringBuilder { ConnectionString = ConnectionString };
        foreach (var own in new[] { "Pooling", "Max Pool Size", "MaxPoolSize" }) driver.Remove(own);
        return H2ConnectionOptions.Parse(driver.ConnectionString);
    }
}
