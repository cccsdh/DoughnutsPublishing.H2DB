using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace DoughnutsPublishing.H2DB.Server;

/// <summary>The hidden Java process that serves one database file.</summary>
internal sealed class EngineProcess : IAsyncDisposable
{
    private const int MaxErrorLength = 4000;

    private readonly Process _process;
    private readonly StringBuilder _errors = new();

    private EngineProcess(Process process, string key)
    {
        _process = process;
        Key = key;
    }

    /// <summary>Stands in for the database name, so only this process can connect.</summary>
    public string Key { get; }
    public int Port { get; private set; }
    public int ProcessId => _process.Id;
    public bool HasExited => _process.HasExited;

    public static async Task<EngineProcess> StartAsync(string database, H2LocalServerOptions options, CancellationToken cancellationToken)
    {
        var h2Jar = options.H2JarPath ?? Directory.EnumerateFiles(EnsureEngineDirectory(), "h2-*.jar").FirstOrDefault(f => Path.GetFileName(f) != "h2-launcher.jar");
        if (h2Jar == null || !File.Exists(h2Jar)) throw new FileNotFoundException($"The H2 engine is missing: {h2Jar ?? JavaLocator.EngineDirectory}");
        var launcher = Path.Combine(EnsureEngineDirectory(), "h2-launcher.jar");

        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var info = new ProcessStartInfo(JavaLocator.Find(options.JavaPath))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = utf8, StandardOutputEncoding = utf8
        };
        info.ArgumentList.Add("-XX:+UseSerialGC");
        foreach (var arg in options.JavaArguments) info.ArgumentList.Add(arg);
        info.ArgumentList.Add("-cp");
        info.ArgumentList.Add(launcher + Path.PathSeparator + Path.GetFullPath(h2Jar));
        info.ArgumentList.Add("H2Launcher");

        var key = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var engine = new EngineProcess(Process.Start(info)!, key);
        try
        {
            engine._process.ErrorDataReceived += (_, e) => engine.AppendError(e.Data);
            engine._process.BeginErrorReadLine();
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(options.StartTimeout);
            string? line;
            try
            {
                await engine._process.StandardInput.WriteAsync($"{key}\n{database}\n".AsMemory(), cts.Token).ConfigureAwait(false);
                await engine._process.StandardInput.FlushAsync(cts.Token).ConfigureAwait(false);
                // Java may print notices of its own first
                do line = await engine._process.StandardOutput.ReadLineAsync(cts.Token).ConfigureAwait(false);
                while (line != null && !line.StartsWith("READY ", StringComparison.Ordinal) && !line.StartsWith("ERROR ", StringComparison.Ordinal));
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"The H2 engine did not start within {options.StartTimeout.TotalSeconds:0.#} seconds. {engine.Errors}");
            }
            catch (IOException)
            {
                line = null; // it died before reading its input
            }

            if (line == null || line.StartsWith("ERROR ", StringComparison.Ordinal))
            {
                if (line == null) await engine._process.WaitForExitAsync(cts.Token).ConfigureAwait(false); // collects the last error output
                if (engine.Errors.Contains("UnsupportedClassVersionError", StringComparison.Ordinal))
                    throw new InvalidOperationException($"The H2 engine needs Java 11 or later, but '{info.FileName}' is older. Set JAVA_HOME or H2LocalServerOptions.JavaPath to a newer one.");
                throw new InvalidOperationException($"The H2 engine could not start: {(line != null ? line[6..] : engine.Errors)}");
            }

            engine.Port = int.Parse(line.AsSpan(6), CultureInfo.InvariantCulture);
            // Keep the pipe empty so the engine can never block on it
            _ = engine._process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, CancellationToken.None);
            return engine;
        }
        catch
        {
            engine.Kill();
            engine._process.Dispose();
            throw;
        }
    }

    private static string EnsureEngineDirectory() => Directory.Exists(JavaLocator.EngineDirectory)
        ? JavaLocator.EngineDirectory
        : throw new DirectoryNotFoundException($"The H2 engine files are missing from '{JavaLocator.EngineDirectory}'. They are deployed with the DoughnutsPublishing.H2DB.Server package.");

    private string Errors { get { lock (_errors) return _errors.ToString().Trim(); } }

    private void AppendError(string? line)
    {
        if (line == null) return;
        lock (_errors)
            if (_errors.Length < MaxErrorLength) _errors.AppendLine(line);
    }

    private void Kill()
    {
        try { _process.Kill(); }
        catch (InvalidOperationException) { } // already exited
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            _process.StandardInput.Close(); // asks the launcher to shut down
        }
        catch (IOException) { }
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try { await _process.WaitForExitAsync(cts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { Kill(); }
        _process.Dispose();
    }
}
