using System.Diagnostics;
using DoughnutsPublishing.H2DB.Server;

namespace DoughnutsPublishing.H2DB.Tests;

[TestClass]
public class LocalServerTests
{
    private string _dir = "";
    private string FilePath => Path.Combine(_dir, "my dätä");
    private string Cs => $"File={FilePath};User=sa";

    [TestInitialize] public void Setup() => _dir = Directory.CreateTempSubdirectory("h2db-host-").FullName;
    // Also proves the engine let go of the file
    [TestCleanup] public void Cleanup() => Directory.Delete(_dir, recursive: true);

    private static bool IsRunning(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited; }
        catch (ArgumentException) { return false; }
    }

    [TestMethod]
    public async Task File_IsCreatedOnRequestAndReopened()
    {
        var missing = await Assert.ThrowsAsync<H2Exception>(() => H2LocalServer.OpenConnectionAsync(Cs));
        Assert.AreEqual(90146, missing.ErrorCode);
        Assert.IsEmpty(Directory.GetFiles(_dir, "*.mv.db"));
        await using (var db = await H2LocalServer.OpenConnectionAsync(Cs + ";Create=true"))
            await db.ExecuteAsync("CREATE TABLE t AS SELECT 7 AS v");
        await using (var db = await H2LocalServer.OpenConnectionAsync($"File={FilePath}.mv.db;User=sa"))
            Assert.AreEqual(7, await db.QueryScalarAsync("SELECT v FROM t"));
    }

    [TestMethod]
    public async Task Engine_IsSharedAndStopsWithItsLastUser()
    {
        int pid;
        await using (var server = await H2LocalServer.StartAsync(FilePath))
        {
            pid = server.ProcessId;
            await using var one = await H2LocalServer.OpenConnectionAsync(Cs + ";Create=true");
            await using var two = await H2LocalServer.OpenConnectionAsync(Cs);
            await using var again = await H2LocalServer.StartAsync(FilePath);
            Assert.AreEqual(pid, again.ProcessId);
            Assert.IsTrue(IsRunning(pid));
        }
        Assert.IsFalse(IsRunning(pid));
    }

    [TestMethod]
    public async Task KilledApplication_LeavesNoEngineAndLosesOnlyUncommittedWork()
    {
        var exe = Path.Combine(AppContext.BaseDirectory, "DoughnutsPublishing.H2DB.TestHost.dll");
        using var app = Process.Start(new ProcessStartInfo("dotnet", [exe, FilePath]) { RedirectStandardOutput = true, RedirectStandardInput = true, UseShellExecute = false })!;
        var line = await app.StandardOutput.ReadLineAsync();
        Assert.StartsWith("ENGINE ", line ?? "(no output)");
        var pid = int.Parse(line![7..]);
        Assert.IsTrue(IsRunning(pid));

        // In use by another application: a clear error, not corruption
        var locked = await Assert.ThrowsAsync<H2Exception>(() => H2LocalServer.OpenConnectionAsync(Cs));
        Assert.AreEqual(90020, locked.ErrorCode);

        app.Kill(); // the application only, not its children
        await app.WaitForExitAsync();
        for (var i = 0; i < 150 && IsRunning(pid); i++) await Task.Delay(100);
        Assert.IsFalse(IsRunning(pid), "the engine must stop by itself");

        await using var db = await H2LocalServer.OpenConnectionAsync(Cs);
        Assert.AreEqual(1L, await db.QueryScalarAsync("SELECT COUNT(*) FROM t"));
    }

    [TestMethod]
    public async Task StartupProblems_AreExplained()
    {
        await Assert.ThrowsAsync<FileNotFoundException>(() => H2LocalServer.StartAsync(FilePath, new() { JavaPath = Path.Combine(_dir, "nojava") }));
        await Assert.ThrowsAsync<FileNotFoundException>(() => H2LocalServer.StartAsync(FilePath, new() { H2JarPath = Path.Combine(_dir, "no.jar") }));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => H2LocalServer.StartAsync(FilePath, new() { JavaArguments = ["-XX:NoSuchOption"] }));
        Assert.Contains("NoSuchOption", ex.Message);
        await Assert.ThrowsAsync<ArgumentException>(() => H2LocalServer.StartAsync(FilePath + ";INIT=x"));
    }

    [TestMethod]
    [DataRow("2.1.214")]
    [DataRow("2.2.224")]
    public async Task OlderFiles_OpenWithTheBundledEngineOrSaySo(string version)
    {
        await using (var db = await H2LocalServer.OpenConnectionAsync(Cs + ";Create=true", new() { H2JarPath = await Engines.JarAsync(version) }))
            await db.ExecuteAsync("CREATE TABLE t AS SELECT 7 AS v");
        try
        {
            await using var db = await H2LocalServer.OpenConnectionAsync(Cs);
            Assert.AreEqual(7, await db.QueryScalarAsync("SELECT v FROM t"));
            Console.WriteLine($"{version}: opened");
        }
        catch (H2Exception ex)
        {
            Console.WriteLine($"{version}: {ex.ErrorCode} {ex.Message}");
            Assert.AreEqual(90048, ex.ErrorCode);
        }
    }
}
