using System.Data.Common;
using System.Globalization;
using System.Text;

namespace DoughnutsPublishing.H2DB;

/// <summary>
/// Where and how to connect. Set the properties, or parse a string such as
/// <c>Server=localhost;Port=9092;Database=~/test;User=sa;Password=secret</c>, <c>File=C:\data\app;User=sa;Create=true</c>
/// or a JDBC URL (<c>jdbc:h2:tcp://localhost/~/test;USER=sa</c>).
/// </summary>
public sealed class H2ConnectionOptions
{
    public const int DefaultPort = 9092;

    public string Server { get; set; } = "localhost";
    public int Port { get; set; } = DefaultPort;

    /// <summary>Database name or path as the server sees it, e.g. <c>~/test</c> or <c>mem:test</c>.</summary>
    public string Database { get; set; } = string.Empty;

    /// <summary>A local database file. Needs the DoughnutsPublishing.H2DB.Server package, which starts an engine for it.</summary>
    public string? File { get; set; }

    /// <summary>Create the database when it does not exist. The server must allow it too. Off by default.</summary>
    public bool Create { get; set; }

    public string User { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;

    /// <summary>Encrypt the connection with TLS. The server must have been started with -tcpSSL.</summary>
    public bool Ssl { get; set; }

    /// <summary>
    /// Accept any server certificate, such as a self-signed one: traffic is encrypted, but the server's identity is not
    /// verified. This does not help with H2's built-in certificate, which is too weak for Windows to accept at all.
    /// </summary>
    public bool TrustServerCertificate { get; set; }

    public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>Default limit for each statement; zero means none.</summary>
    public TimeSpan CommandTimeout { get; set; } = TimeSpan.Zero;

    /// <summary>Rows fetched from the server at a time.</summary>
    public int FetchSize { get; set; } = 256;

    /// <summary>H2 settings passed to the server unchanged, e.g. MODE=PostgreSQL. The server rejects unknown names.</summary>
    public IDictionary<string, string> Settings { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    public static H2ConnectionOptions Parse(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        var options = new H2ConnectionOptions();
        var text = connectionString.Trim();
        if (text.StartsWith("jdbc:h2:", StringComparison.OrdinalIgnoreCase))
        {
            options.ParseUrl(text["jdbc:h2:".Length..]);
        }
        else
        {
            var builder = new DbConnectionStringBuilder { ConnectionString = text };
            foreach (string key in builder.Keys) options.Set(key, Convert.ToString(builder[key], CultureInfo.InvariantCulture)!);
        }
        options.Validate();
        return options;
    }

    public H2ConnectionOptions Clone()
    {
        var copy = new H2ConnectionOptions
        {
            Server = Server, Port = Port, Database = Database, File = File, Create = Create, User = User, Password = Password, Ssl = Ssl,
            TrustServerCertificate = TrustServerCertificate, ConnectTimeout = ConnectTimeout, CommandTimeout = CommandTimeout, FetchSize = FetchSize
        };
        foreach (var (k, v) in Settings) copy.Settings[k] = v;
        return copy;
    }

    internal void Validate()
    {
        if (File == null && string.IsNullOrWhiteSpace(Database)) throw new ArgumentException("The connection needs a Database (on a server) or a File.");
        if (File != null && Database.Length > 0) throw new ArgumentException("Set either Database or File, not both.");
        if (Port is < 1 or > 65535) throw new ArgumentException($"Invalid port {Port}.");
        if (FetchSize < 1) throw new ArgumentException("FetchSize must be at least 1.");
    }

    private void ParseUrl(string url)
    {
        var parts = SplitSettings(url);
        var target = parts[0];
        if (StartsWith("tcp:") || StartsWith("ssl:"))
        {
            Ssl = StartsWith("ssl:");
            target = target[4..];
            if (target.StartsWith("//", StringComparison.Ordinal)) target = target[2..];
            var slash = target.IndexOf('/');
            if (slash < 0) throw new ArgumentException("The H2 URL has no database name after the server.");
            Database = target[(slash + 1)..];
            var host = target[..slash];
            var colon = host.LastIndexOf(':');
            if (colon > host.LastIndexOf(']'))
            {
                Port = ParseInt("port", host[(colon + 1)..]);
                host = host[..colon];
            }
            Server = host.Trim('[', ']');
        }
        else if (StartsWith("mem:") || StartsWith("zip:") || StartsWith("nio") || StartsWith("split:"))
        {
            throw new ArgumentException($"'{target}' only works inside a Java process. Connect to a server or use a file.");
        }
        else
        {
            File = StartsWith("file:") ? target[5..] : target;
        }

        foreach (var setting in parts.Skip(1).Where(s => s.Length > 0))
        {
            var eq = setting.IndexOf('=');
            if (eq <= 0) throw new ArgumentException("Every setting in an H2 URL must be written as NAME=value.");
            var name = setting[..eq].Trim();
            // In a URL these are H2's own settings, never ours
            if (name.Equals("USER", StringComparison.OrdinalIgnoreCase)) User = setting[(eq + 1)..];
            else if (name.Equals("PASSWORD", StringComparison.OrdinalIgnoreCase)) Password = setting[(eq + 1)..];
            else if (name.Equals("IFEXISTS", StringComparison.OrdinalIgnoreCase)) Create = !ParseBool(name, setting[(eq + 1)..]);
            else Settings[name] = setting[(eq + 1)..];
        }

        bool StartsWith(string prefix) => parts[0].StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    // Splits on ';' except where escaped as '\;'
    private static List<string> SplitSettings(string text)
    {
        var parts = new List<string>();
        var sb = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\\' && i + 1 < text.Length && text[i + 1] == ';') { sb.Append(';'); i++; }
            else if (text[i] == ';') { parts.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(text[i]);
        }
        parts.Add(sb.ToString());
        return parts;
    }

    private void Set(string key, string value)
    {
        switch (key.Replace(" ", "").ToLowerInvariant())
        {
            case "server" or "host" or "datasource": Server = value; break;
            case "port": Port = ParseInt(key, value); break;
            case "database": Database = value; break;
            case "file": File = value; break;
            case "create": Create = ParseBool(key, value); break;
            case "user" or "userid" or "username" or "uid": User = value; break;
            case "password" or "pwd": Password = value; break;
            case "ssl": Ssl = ParseBool(key, value); break;
            case "trustservercertificate": TrustServerCertificate = ParseBool(key, value); break;
            case "connecttimeout": ConnectTimeout = TimeSpan.FromSeconds(ParseInt(key, value)); break;
            case "commandtimeout": CommandTimeout = TimeSpan.FromSeconds(ParseInt(key, value)); break;
            case "fetchsize": FetchSize = ParseInt(key, value); break;
            default: Settings[key] = value; break;
        }
    }

    private static int ParseInt(string key, string value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : throw new ArgumentException($"Invalid value '{value}' for {key}.");

    private static bool ParseBool(string key, string value) => value.Trim().ToLowerInvariant() switch
    {
        "true" or "yes" or "1" => true,
        "false" or "no" or "0" => false,
        _ => throw new ArgumentException($"Invalid value '{value}' for {key}; use true or false.")
    };

    /// <summary>Describes the target without the password.</summary>
    public override string ToString() => File != null ? $"File={File};User={User}" : $"Server={Server};Port={Port};Database={Database};User={User}";
}
