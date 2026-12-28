#:project ../../DoughnutsPublishing.H2DB.Server
#:property PublishAot=false
#:property ManagePackageVersionsCentrally=false
// Usage: load.cs <HSQLDB .script file> <exported data> <new H2 file, without .mv.db> <table>...
using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using DoughnutsPublishing.H2DB;
using DoughnutsPublishing.H2DB.Server;

var tables = args[3..];
bool Wanted(string line, string prefix) => tables.Any(t => line.StartsWith($"{prefix} {t}(", StringComparison.Ordinal) || line.StartsWith($"{prefix} {t} ", StringComparison.Ordinal));
var script = File.ReadAllLines(args[0]);

await using var db = await H2LocalServer.OpenConnectionAsync($"File={args[2]};User=SA;Create=true");
// The original definitions are valid H2 SQL as they are
foreach (var line in script.Where(l => Wanted(l, "CREATE CACHED TABLE"))) await db.ExecuteAsync(line);

using var data = new BinaryReader(new BufferedStream(File.OpenRead(args[1]), 1 << 20));
int Int() => BinaryPrimitives.ReadInt32BigEndian(data.ReadBytes(4));
await db.BeginTransactionAsync();
foreach (var table in tables)
{
    List<H2Type> types;
    await using (var r = await db.QueryAsync($"SELECT * FROM {table} WHERE FALSE")) types = [.. r.Columns.Select(c => c.Type.Type)];
    await using var insert = await db.PrepareAsync($"INSERT INTO {table} VALUES ({string.Join(", ", types.Select(_ => "?"))})");
    while (data.ReadByte() == 1)
    {
        var row = new object?[types.Count];
        for (var i = 0; i < row.Length; i++)
        {
            var length = Int();
            if (length >= 0) row[i] = Parse(types[i], data.ReadBytes(length));
        }
        await insert.ExecuteAsync(row);
    }
}
await db.CommitAsync();
foreach (var line in script.Where(l => Wanted(l, "ALTER TABLE") && l.Contains(" RESTART WITH "))) await db.ExecuteAsync(line);

static object Parse(H2Type type, byte[] bytes)
{
    if (type == H2Type.VarBinary) return bytes;
    var s = Encoding.UTF8.GetString(bytes);
    var inv = CultureInfo.InvariantCulture;
    return type switch
    {
        H2Type.BigInt => long.Parse(s, inv),
        H2Type.Integer => int.Parse(s, inv),
        H2Type.Boolean => bool.Parse(s),
        H2Type.Double => double.Parse(s, inv),
        H2Type.Numeric => decimal.Parse(s, inv),
        H2Type.Date => DateOnly.ParseExact(s, "yyyy-MM-dd", inv),
        H2Type.Char or H2Type.VarChar or H2Type.VarCharIgnoreCase => s,
        _ => throw new NotSupportedException($"{type}")
    };
}
