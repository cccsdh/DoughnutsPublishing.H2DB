// Opens a database file, inserts an uncommitted and a committed row, reports the engine's process id and waits to be killed.
using DoughnutsPublishing.H2DB.Server;

await using var server = await H2LocalServer.StartAsync(args[0]);
await using var db = await H2LocalServer.OpenConnectionAsync($"File={args[0]};User=sa;Create=true");
await db.ExecuteAsync("CREATE TABLE t (id INT)");
await db.ExecuteAsync("INSERT INTO t VALUES (1)");
await db.BeginTransactionAsync();
await db.ExecuteAsync("INSERT INTO t VALUES (2)");
Console.WriteLine($"ENGINE {server.ProcessId}");
Console.ReadLine();
