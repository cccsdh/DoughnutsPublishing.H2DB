# DoughnutsPublishing.H2DB

Use [H2](https://www.h2database.com) databases from .NET. The driver speaks H2's own network protocol in C#: no IKVM and no Java inside your process. ADO.NET and Entity Framework Core providers are built on it. It works with H2 2.0.202 and later.

| Package | Use it to |
|---|---|
| `DoughnutsPublishing.H2DB` | Connect to a running H2 server. No dependencies. |
| `DoughnutsPublishing.H2DB.Data` | Use a server through ADO.NET (`DbConnection`), with connection pooling and named parameters. |
| `DoughnutsPublishing.H2DB.EntityFrameworkCore` | Use a server with Entity Framework Core 10: `options.UseH2(...)`. |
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

## ADO.NET

```
dotnet add package DoughnutsPublishing.H2DB.Data
```

```csharp
using DoughnutsPublishing.H2DB.Data;

await using var db = new H2DbConnection("Server=localhost;Database=~/test;User=sa;Password=secret");
await db.OpenAsync();
await using var command = db.CreateCommand();
command.CommandText = "SELECT name FROM person WHERE id = @id";
command.Parameters.AddWithValue("@id", 1);
var name = await command.ExecuteScalarAsync();
```

- Connections are pooled. `Pooling=false` turns that off, and `Max Pool Size` (default 100) limits the pool. Settings changed with `SET` stay in effect for the next user of a pooled connection.
- A command holds one statement.
- `DATE` and `TIME` columns are read as `DateOnly` and `TimeOnly`.
- Errors are `H2DbException`, with `SqlState`, H2's `Number`, and `IsTransient` for deadlocks, lock timeouts and lost connections.
- The driver is asynchronous. The synchronous methods block a thread while they wait.
- To use a local file, start it with `H2LocalServer.StartAsync(file)` and put the server, port and database of its `CreateConnectionOptions()` in the connection string.

## Entity Framework Core

```
dotnet add package DoughnutsPublishing.H2DB.EntityFrameworkCore
```

It brings the driver and the ADO.NET provider with it, and needs .NET 10 and Entity Framework Core 10.0.16 or a later 10.0 version.

```csharp
using Microsoft.EntityFrameworkCore;

var options = new DbContextOptionsBuilder<LibraryContext>()
    .UseH2("Server=localhost;Database=~/test;User=sa;Password=secret", h2 => h2.EnableRetryOnFailure())
    .Options;

await using var db = new LibraryContext(options);
db.Books.Add(new Book { Title = "Dune", Published = new DateOnly(1965, 8, 1) });
await db.SaveChangesAsync();
var old = await db.Books.Where(b => b.Published.Year < 1970).OrderBy(b => b.Title).ToListAsync();

class LibraryContext(DbContextOptions<LibraryContext> options) : DbContext(options)
{
    public DbSet<Book> Books => Set<Book>();
}

class Book
{
    public int Id { get; set; }
    public required string Title { get; set; }
    public DateOnly Published { get; set; }
}
```

With dependency injection: `services.AddDbContext<LibraryContext>(o => o.UseH2(connectionString))`. `EnableRetryOnFailure` repeats operations that failed on a deadlock, a lock timeout or a lost connection. `UseH2` also takes an existing `H2DbConnection`.

Supported: queries, `SaveChanges` with generated keys and concurrency tokens, `ExecuteUpdate` and `ExecuteDelete`, transactions, `EnsureCreated` and `GenerateCreateScript`.

Not supported:

- Migrations and scaffolding.
- Queries that need a lateral join (`APPLY`), filtered indexes, `rowversion` and JSON columns. These throw.
- Subtracting dates in a query, and `Math.Round`, which rounds halves differently in H2. Use `AddDays` and similar, or calculate after loading.

Strings without a maximum length are stored as `CLOB` and `byte[]` as `BLOB`; `[MaxLength]` gives `VARCHAR(n)` and `VARBINARY(n)`. `DateTimeOffset` is `TIMESTAMP(7) WITH TIME ZONE`, `decimal` is `NUMERIC(18,2)` unless `[Precision]` says otherwise, and `TimeSpan` is an `INTERVAL`. Names are quoted, so they keep their case.

Don't create schemas while other connections create tables or insert rows. In H2 2.6.260, `CREATE SCHEMA` can deadlock with them inside the server until the lock timeout (2 seconds by default) fails one of them. This includes `EnsureCreated` with a model that uses `HasDefaultSchema`, so create the database before the application starts working.

`SaveChanges` sends one statement per row, so use plain SQL to load large amounts of data.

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

About the driver itself:

- Parameters are positional: `?`.
- A connection runs one operation at a time. There is no connection pool; `DoughnutsPublishing.H2DB.Data` has one.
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
