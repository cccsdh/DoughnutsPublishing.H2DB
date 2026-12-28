using System.Collections.Concurrent;
using System.Security.Cryptography;
using DoughnutsPublishing.H2DB.Server;

[assembly: Parallelize(Workers = 6, Scope = ExecutionScope.MethodLevel)]

namespace DoughnutsPublishing.H2DB.Tests;

/// <summary>
/// One running engine per H2 version, shared by all tests. Tests use uniquely named tables. The bundled engine works on a copy
/// of the default test database when this machine has one (see build/testdb/convert.sh), otherwise on an empty database.
/// </summary>
[TestClass]
public static class Engines
{
    public const string Bundled = "bundled";

    /// <summary>
    /// The default test database, or null when this machine has none. It is a private library, so it is not in the repository.
    /// The H2DB_TEST_DATABASE environment variable names another file.
    /// </summary>
    public static string? DefaultDatabase { get; } = FindDefaultDatabase();

    private static string? FindDefaultDatabase()
    {
        if (Environment.GetEnvironmentVariable("H2DB_TEST_DATABASE") is { Length: > 0 } configured)
            return File.Exists(configured) ? configured : throw new FileNotFoundException("H2DB_TEST_DATABASE names a missing file.", configured);
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DoughnutsPublishing", "H2DB", "testdata", "readerware.mv.db");
        return File.Exists(path) ? path : null;
    }

    private static readonly Dictionary<string, string> Sha256 = new()
    {
        ["2.1.214"] = "d623cdc0f61d218cf549a8d09f1c391ff91096116b22e2475475fce4fbe72bd0",
        ["2.2.224"] = "b9d8f19358ada82a4f6eb5b174c6cfe320a375b5a9cb5a4fe456d623e6e55497"
    };

    private static readonly ConcurrentDictionary<string, Lazy<Task<H2LocalServer>>> Servers = new();
    private static readonly ConcurrentDictionary<string, Lazy<Task<string?>>> Jars = new();
    private static readonly ConcurrentQueue<string> Schemas = new();
    private static readonly string Folder = Directory.CreateTempSubdirectory("h2db-tests-").FullName;

    public static IEnumerable<object[]> Versions => [[Bundled], ["2.2.224"], ["2.1.214"]];

    /// <summary>Path of an older engine, downloaded once and checked; null for the bundled one.</summary>
    public static Task<string?> JarAsync(string version) => Jars.GetOrAdd(version, v => new(() => DownloadAsync(v))).Value;

    private static async Task<string?> DownloadAsync(string version)
    {
        if (version == Bundled) return null;
        var path = Path.Combine(Path.GetTempPath(), "h2db-test-engines", $"h2-{version}.jar");
        if (!File.Exists(path) || Hash(await File.ReadAllBytesAsync(path)) != Sha256[version])
        {
            using var http = new HttpClient();
            var bytes = await http.GetByteArrayAsync($"https://repo1.maven.org/maven2/com/h2database/h2/{version}/h2-{version}.jar");
            Assert.AreEqual(Sha256[version], Hash(bytes), "downloaded engine does not match its checksum");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            // Moved into place, because another test run may be downloading it too
            var partial = $"{path}.{Guid.NewGuid():N}";
            await File.WriteAllBytesAsync(partial, bytes);
            File.Move(partial, path, overwrite: true);
        }
        return path;
        static string Hash(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));
    }

    public static async Task<H2ConnectionOptions> OptionsAsync(string version)
    {
        var server = await Servers.GetOrAdd(version, v => new(() => StartAsync(v))).Value;
        var options = server.CreateConnectionOptions();
        options.User = "sa";
        options.Password = "pw d€";
        options.Create = true;
        return options;
    }

    private static async Task<H2LocalServer> StartAsync(string version)
    {
        var file = Path.Combine(Folder, "db-" + version);
        // Older engines cannot open a file written by the bundled one
        var useDefault = version == Bundled && DefaultDatabase != null;
        if (useDefault) File.Copy(DefaultDatabase!, file + ".mv.db");
        var server = await H2LocalServer.StartAsync(file, new H2LocalServerOptions { H2JarPath = await JarAsync(version) });
        if (useDefault)
        {
            var options = server.CreateConnectionOptions();
            options.User = "sa";
            await using var db = await H2Connection.OpenAsync(options);
            await db.ExecuteAsync("ALTER USER sa SET PASSWORD 'pw d€'");
        }
        if (version == Bundled)
        {
            // Created before any test runs: CREATE SCHEMA deadlocks with a CREATE TABLE on another connection. It holds H2's
            // internal database monitor while it waits for the catalog's lock, and CREATE TABLE takes them the other way round
            // (H2 2.6.260). Both then wait until the lock timeout.
            var options = server.CreateConnectionOptions();
            (options.User, options.Password, options.Create) = ("sa", "pw d€", true);
            await using var db = await H2Connection.OpenAsync(options);
            for (var i = 0; i < 100; i++)
            {
                var schema = NewName();
                await db.ExecuteAsync($"CREATE SCHEMA \"{schema}\"");
                Schemas.Enqueue(schema);
            }
        }
        return server;
    }

    public static async Task<H2Connection> ConnectAsync(string version, Action<H2ConnectionOptions>? configure = null)
    {
        var options = await OptionsAsync(version);
        configure?.Invoke(options);
        return await H2Connection.OpenAsync(options);
    }

    /// <summary>An empty schema of the bundled engine's database, for one test.</summary>
    public static async Task<string> SchemaAsync()
    {
        await OptionsAsync(Bundled); // starts the engine
        return Schemas.TryDequeue(out var schema) ? schema : throw new InvalidOperationException("More tests than schemas: create more in StartAsync.");
    }

    public static string NewName() => "T" + Guid.NewGuid().ToString("N");

    [AssemblyCleanup]
    public static async Task Cleanup()
    {
        foreach (var s in Servers.Values) await (await s.Value).DisposeAsync();
        Directory.Delete(Folder, recursive: true);
    }
}
