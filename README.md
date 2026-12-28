# DoughnutsPublishing.H2DB

Use [H2](https://www.h2database.com) databases from .NET. The driver speaks H2's own network protocol in C#: no ADO.NET, no IKVM and no Java inside your process. It works with H2 2.0.202 and later.

| Package | Use it to |
|---|---|
| `DoughnutsPublishing.H2DB` | Connect to a running H2 server. No dependencies. |
| `DoughnutsPublishing.H2DB.Server` | Also open local `.mv.db` files. Runs the official H2 engine in a hidden process that starts and stops on its own. Needs Java 11 or later. |
| `DoughnutsPublishing.H2DB.Server.Runtime.win-x64` / `.linux-x64` | Ship Java with your application (about 60 to 70 MB), so users don't have to install it. |

## Connect to a server

```csharp
using DoughnutsPublishing.H2DB;

await using var db = await H2Connection.OpenAsync("Server=localhost;Port=9092;Database=~/test;User=sa;Password=secret");

await db.ExecuteAsync("INSERT INTO person (id, name) VALUES (?, ?)", [1, "Ada"]);

await using var people = await db.QueryAsync("SELECT id, name FROM person WHERE id > ?", [0]);
while (await people.ReadAsync())
    Console.WriteLine($"{people.Get<int>("id")}: {people.GetString("name")}");
```

JDBC URLs such as `jdbc:h2:tcp://localhost/~/test;USER=sa` work too.

## Open a file

```csharp
using DoughnutsPublishing.H2DB.Server;

await using var db = await H2LocalServer.OpenConnectionAsync(@"File=C:\data\app;User=sa;Create=true");
```

Starting the engine takes about a second. To open and close connections often, keep the object from `H2LocalServer.StartAsync(file)` for as long as you need the file; connections then reuse the running engine.

Only one application can have a file open at a time. To share a database, run an H2 server and connect to it.

The included engine (2.6.260) opens files written by H2 2.2.224, but not by 2.1.214. For an older file, set `H2LocalServerOptions.H2JarPath` to that version's jar, or upgrade the file with H2's `SCRIPT` and `RUNSCRIPT`.

## Connection settings

| Name | Default | Meaning |
|---|---|---|
| `Server`, `Port` | `localhost`, `9092` | The H2 server |
| `Database` | | Database name or path as the server sees it |
| `File` | | A local file, instead of `Database` |
| `Create` | `false` | Create the database if it doesn't exist |
| `User`, `Password` | empty | |
| `Ssl` | `false` | Encrypt with TLS |
| `TrustServerCertificate` | `false` | Accept any certificate, such as a self-signed one, without verifying the server |
| `ConnectTimeout`, `CommandTimeout` | `15`, `0` | Seconds; 0 means no limit |
| `FetchSize` | `256` | Rows fetched at a time |

For TLS, give the H2 server its own certificate (Java's `javax.net.ssl.keyStore` properties). H2's built-in one dates from 2005 and uses MD5 and a 1024-bit key; Windows refuses the connection.

Any other name is passed to H2 as a setting, for example `MODE=PostgreSQL`.

## Good to know

- Parameters are positional: `?`.
- A connection runs one operation at a time. There is no connection pool.
- Most DDL statements commit the current transaction. That is how H2 works.
- H2 can store values .NET can't, such as 40-digit numbers and nanoseconds. `GetValue` throws `OverflowException` for those instead of rounding; `GetString` returns them in full.
- Large objects are loaded into memory with their row.
- Errors are `H2Exception`, with `SqlState` and H2's `ErrorCode`. Timeouts are `TimeoutException`.

## Building

Needs the .NET 10 SDK and a JDK (11 or later; 21 for the runtime packages). The H2 engine is downloaded from Maven Central and checked against a pinned checksum.

```
dotnet test
sh build/build-runtime.sh "$JAVA_HOME" out/win-x64
dotnet pack DoughnutsPublishing.H2DB.Server.Runtime -p:Platform_Rid=win-x64 -p:RuntimeDir=<full path>/out/win-x64
```

A push to `main` that changes more than documentation publishes all packages to nuget.org, if the tests pass on Windows and Linux. Versions are the UTC date and the build number, for example `2026.12.28.42`.

MIT licensed. H2 and OpenJDK have their own licences; see the notices in each package.

## Test database

By default the tests run the bundled engine on a copy of a real database, a Readerware book library. It is private, so it is not in this repository; without it those tests start from an empty database and `ReaderwareTests` is skipped. To create it from a Readerware 4 (HSQLDB) database:

```bash
sh build/testdb/convert.sh <folder with the Readerware files>
```

This leaves out borrowers and loans, compares every other cell with the original, and writes `DoughnutsPublishing/H2DB/testdata/readerware.mv.db` in your local application data folder. Set `H2DB_TEST_DATABASE` to use a file somewhere else.
