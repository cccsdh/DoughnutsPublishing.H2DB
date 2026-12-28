using System.Diagnostics;
using System.Numerics;

namespace DoughnutsPublishing.H2DB.Tests;

/// <summary>The driver against real engines of each supported version.</summary>
[TestClass]
public class DriverTests
{
    private const string LongQuery = "SELECT COUNT(*) FROM SYSTEM_RANGE(1, 100000000) A, SYSTEM_RANGE(1, 100000) B WHERE A.X + B.X = 7";

    private static IEnumerable<object[]> Versions => Engines.Versions;

    // SQL type, value sent, what the engine itself says it stored, value read back when different
    private static readonly (string Type, object Value, string Stored, object? Read)[] Values =
    [
        ("BOOLEAN", true, "TRUE", null),
        ("TINYINT", sbyte.MinValue, "-128", null),
        ("SMALLINT", short.MinValue, "-32768", null),
        ("SMALLINT", (byte)255, "255", (short)255),
        ("INTEGER", int.MinValue, "-2147483648", null),
        ("BIGINT", long.MinValue, "-9223372036854775808", null),
        ("BIGINT", uint.MaxValue, "4294967295", (long)uint.MaxValue),
        ("NUMERIC(30, 4)", -12345678901234567890.1234m, "-12345678901234567890.1234", null),
        ("NUMERIC(20)", ulong.MaxValue, "18446744073709551615", (decimal)ulong.MaxValue),
        ("NUMERIC(20)", BigInteger.Parse("99999999999999999999"), "99999999999999999999", 99999999999999999999m),
        ("DECFLOAT(20)", 1.5m, "1.5", null),
        ("REAL", 1.5f, "1.5", null),
        ("DOUBLE PRECISION", -2.25, "-2.25", null),
        ("DOUBLE PRECISION", double.NaN, "NaN", null),
        ("DOUBLE PRECISION", double.PositiveInfinity, "Infinity", null),
        ("VARCHAR(100)", "O'Hara é€😀\n", "O'Hara é€😀\n", null),
        ("VARCHAR(10)", "", "", null),
        ("CHAR(3)", "ab", "ab ", "ab "),
        ("VARCHAR_IGNORECASE(10)", "Ab", "Ab", null),
        ("CLOB", "small é€", "small é€", null),
        ("UUID", Guid.Parse("6f9619ff-8b86-d011-b42d-00c04fc964ff"), "6f9619ff-8b86-d011-b42d-00c04fc964ff", null),
        ("DATE", new DateOnly(2024, 2, 29), "2024-02-29", null),
        ("DATE", DateOnly.MinValue, "0001-01-01", null),
        ("DATE", DateOnly.MaxValue, "9999-12-31", null),
        ("TIME(7)", new TimeOnly(23, 59, 59).Add(TimeSpan.FromTicks(9999999)), "23:59:59.9999999", null),
        ("TIME(0) WITH TIME ZONE", new H2TimeWithTimeZone(new TimeOnly(1, 2, 3), new TimeSpan(-5, -30, 0)), "01:02:03-05:30", null),
        ("TIMESTAMP(7)", new DateTime(2024, 2, 29, 13, 14, 15).AddTicks(1234567), "2024-02-29 13:14:15.1234567", null),
        ("TIMESTAMP(7)", DateTime.MaxValue, "9999-12-31 23:59:59.9999999", null),
        ("TIMESTAMP(0) WITH TIME ZONE", new DateTimeOffset(2024, 2, 29, 13, 14, 15, new TimeSpan(5, 45, 0)), "2024-02-29 13:14:15+05:45", null),
        ("INTERVAL DAY TO SECOND(7)", new TimeSpan(-1, -2, -3, -4, -500), "INTERVAL '-1 02:03:04.5' DAY TO SECOND", new H2Interval(H2IntervalQualifier.DayToSecond, true, 1, 7384500000000)),
        ("INTERVAL YEAR TO MONTH", new H2Interval(H2IntervalQualifier.YearToMonth, false, 3, 7), "INTERVAL '3-7' YEAR TO MONTH", null),
        ("INTERVAL SECOND(5, 3)", new H2Interval(H2IntervalQualifier.Second, true, 0, 250000000), "INTERVAL '-0.25' SECOND", null),
        ("ENUM('red', 'it''s')", "it's", "it's", null),
        ("JSON", new H2Json("{\"a\":[1,null]}"), "{\"a\":[1,null]}", "{\"a\":[1,null]}"),
    ];

    [TestMethod]
    [DynamicData(nameof(Versions))]
    public async Task EveryType_RoundTrips(string version)
    {
        await using var db = await Engines.ConnectAsync(version);
        foreach (var (type, value, stored, read) in Values)
        {
            var t = Engines.NewName();
            await db.ExecuteAsync($"CREATE TABLE {t} (id INT, v {type})");
            Assert.AreEqual(2, await db.ExecuteAsync($"INSERT INTO {t} VALUES (1, ?), (2, ?)", [value, null]), type);
            await using var r = await db.QueryAsync($"SELECT v, CAST(v AS VARCHAR) FROM {t} ORDER BY id");
            Assert.IsTrue(await r.ReadAsync());
            Assert.AreEqual(read ?? value, r.GetValue(0), type);
            Assert.AreEqual(stored, r.GetString(1), type);
            if (value is not (bool or double or float)) Assert.AreEqual(stored, r.GetString(0), $"{type} as text");
            Assert.IsTrue(await r.ReadAsync());
            Assert.IsNull(r.GetValue(0), type);
            Assert.IsNull(r.GetString(0), type);
            Assert.IsFalse(await r.ReadAsync());
            await db.ExecuteAsync($"DROP TABLE {t}");
        }
    }

    [TestMethod]
    [DynamicData(nameof(Versions))]
    public async Task BinaryArraysAndRows_RoundTrip(string version)
    {
        await using var db = await Engines.ConnectAsync(version);
        await using var r = await db.QueryAsync("""
            SELECT CAST(? AS VARBINARY(10)), CAST(? AS BINARY(2)), CAST(? AS INTEGER ARRAY), CAST(? AS VARCHAR ARRAY),
                   ROW(1, 'x', NULL), CAST('SRID=4326;POINT (1 2)' AS GEOMETRY(POINT, 4326)), CAST(ARRAY['b'] AS ENUM('a', 'b') ARRAY)
            """, [new byte[] { 0, 255 }, new byte[] { 1, 2 }, new[] { 1, 2 }, new object?[] { "a", null }]);
        Assert.IsTrue(await r.ReadAsync());
        CollectionAssert.AreEqual(new byte[] { 0, 255 }, r.Get<byte[]>(0));
        CollectionAssert.AreEqual(new byte[] { 1, 2 }, r.Get<byte[]>(1));
        CollectionAssert.AreEqual(new object[] { 1, 2 }, r.Get<object?[]>(2));
        CollectionAssert.AreEqual(new object?[] { "a", null }, r.Get<object?[]>(3));
        CollectionAssert.AreEqual(new object?[] { 1, "x", null }, r.Get<object?[]>(4));
        Assert.IsNotEmpty(r.Get<byte[]>(5));
        CollectionAssert.AreEqual(new object[] { "b" }, r.Get<object?[]>(6));
        Assert.AreEqual(H2Type.Integer, r.Columns[2].Type.ElementType!.Type);
    }

    [TestMethod]
    [DynamicData(nameof(Versions))]
    public async Task LargeObjects_RoundTrip(string version)
    {
        await using var db = await Engines.ConnectAsync(version);
        var t = Engines.NewName();
        await db.ExecuteAsync($"CREATE TABLE {t} (id INT, b BLOB, c CLOB)");
        foreach (var size in new[] { 0, 300, 70_000, 1_500_000 })
        {
            var bytes = new byte[size];
            new Random(size).NextBytes(bytes);
            var text = string.Concat(Enumerable.Repeat("é€😀x", size / 5));
            await db.ExecuteAsync($"INSERT INTO {t} VALUES (?, ?, ?)", [size, bytes, text]);
            Assert.AreEqual((long)size, await db.QueryScalarAsync($"SELECT OCTET_LENGTH(b) FROM {t} WHERE id = ?", [size]));
            await using var r = await db.QueryAsync($"SELECT b, c FROM {t} WHERE id = ?", [size]);
            Assert.IsTrue(await r.ReadAsync());
            Assert.IsTrue(bytes.AsSpan().SequenceEqual(r.Get<byte[]>(0)), $"BLOB of {size}");
            Assert.IsTrue(text == r.GetString(1), $"CLOB of {size}");
        }
    }

    [TestMethod]
    [DynamicData(nameof(Versions))]
    public async Task ValuesDotNetCannotHold_ThrowButReadAsText(string version)
    {
        await using var db = await Engines.ConnectAsync(version);
        await using var r = await db.QueryAsync("""
            SELECT CAST('1234567890123456789012345678901234567890.5' AS NUMERIC(41, 1)), DATE '-0044-03-15', TIME '01:02:03.123456789',
                   TIMESTAMP '10000-01-01 00:00:00', CAST('Infinity' AS DECFLOAT)
            """);
        Assert.IsTrue(await r.ReadAsync());
        string[] expected = ["1234567890123456789012345678901234567890.5", "-0044-03-15", "01:02:03.123456789", "10000-01-01 00:00:00", "Infinity"];
        for (var i = 0; i < expected.Length; i++)
        {
            Assert.AreEqual(expected[i], r.GetString(i));
            Assert.Throws<OverflowException>(() => r.GetValue(i), expected[i]);
        }
    }

    [TestMethod]
    [DynamicData(nameof(Versions))]
    public async Task Errors_LeaveTheConnectionUsable(string version)
    {
        await using var db = await Engines.ConnectAsync(version);
        await db.ExecuteAsync($"CREATE TABLE {Engines.NewName()} (id INT)");
        var missing = await Assert.ThrowsAsync<H2Exception>(() => db.ExecuteAsync("SELECT * FROM missing_table"));
        Assert.AreEqual("42S02", missing.SqlState);
        await Assert.ThrowsAsync<H2Exception>(() => db.ExecuteAsync("SELEC 1"));
        await Assert.ThrowsAsync<H2Exception>(() => db.ExecuteAsync("SELECT 1/0"));
        await Assert.ThrowsAsync<ArgumentException>(() => db.ExecuteAsync("SELECT ?"));
        await Assert.ThrowsAsync<NotSupportedException>(() => db.ExecuteAsync("SELECT ?, ?", [1, new Version(1, 0)]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.QueryAsync("SET @x = 1"));
        Assert.AreEqual(1, await db.QueryScalarAsync("SELECT 1"));
    }

    [TestMethod]
    [DynamicData(nameof(Versions))]
    public async Task ErrorPartwayThroughRows_IsReportedAndRecovered(string version)
    {
        await using var db = await Engines.ConnectAsync(version, o => o.FetchSize = 10);
        await db.ExecuteAsync("SET LAZY_QUERY_EXECUTION TRUE");
        var rows = 0;
        await Assert.ThrowsAsync<H2Exception>(async () =>
        {
            await using var r = await db.QueryAsync("SELECT 10 / (X - 35) FROM SYSTEM_RANGE(1, 100)");
            while (await r.ReadAsync()) rows++;
        });
        Assert.AreEqual(30, rows, "complete batches before the error are delivered");
        Assert.AreEqual(1, await db.QueryScalarAsync("SELECT 1"));
    }

    [TestMethod]
    [DynamicData(nameof(Versions))]
    public async Task Batches_DeliverEveryRowOnce(string version)
    {
        await using var db = await Engines.ConnectAsync(version, o => o.FetchSize = 7);
        foreach (var lazy in new[] { "FALSE", "TRUE" })
            foreach (var count in new[] { 0, 1, 6, 7, 8, 14, 1000 })
            {
                await db.ExecuteAsync($"SET LAZY_QUERY_EXECUTION {lazy}");
                await using var r = await db.QueryAsync("SELECT X FROM SYSTEM_RANGE(1, ?)", [count]);
                var values = new List<long>();
                while (await r.ReadAsync()) values.Add(r.Get<long>(0));
                CollectionAssert.AreEqual(Enumerable.Range(1, count).Select(i => (long)i).ToList(), values);
                Assert.IsFalse(await r.ReadAsync());
            }
    }

    [TestMethod]
    [DynamicData(nameof(Versions))]
    public async Task OpenResultsAndStatements_SurviveManyOtherStatements(string version)
    {
        await using var db = await Engines.ConnectAsync(version, o => o.FetchSize = 2);
        await using var statement = await db.PrepareAsync("SELECT CAST(? AS INT) + 1");
        await using var first = await db.QueryAsync("SELECT X FROM SYSTEM_RANGE(1, 20)");
        await using var second = await db.QueryAsync("SELECT X FROM SYSTEM_RANGE(1, 20)");
        for (var n = 1; n <= 20; n++)
        {
            Assert.IsTrue(await first.ReadAsync() && await second.ReadAsync());
            Assert.AreEqual((long)n, first.GetValue(0));
            Assert.AreEqual((long)n, second.GetValue(0));
            for (var i = 0; i < 80; i++) await db.ExecuteAsync("SELECT 1");
        }
        await using var r = await statement.QueryAsync([41]);
        Assert.IsTrue(await r.ReadAsync());
        Assert.AreEqual(42, r.GetValue(0));
    }

    [TestMethod]
    [DynamicData(nameof(Versions))]
    public async Task Transactions_CommitAndRollBack(string version)
    {
        await using var db = await Engines.ConnectAsync(version);
        await using var other = await Engines.ConnectAsync(version);
        var t = Engines.NewName();
        await db.ExecuteAsync($"CREATE TABLE {t} (id INT PRIMARY KEY)");
        Task<object?> Count() => other.QueryScalarAsync($"SELECT COUNT(*) FROM {t}");

        await db.BeginTransactionAsync();
        await db.ExecuteAsync($"INSERT INTO {t} VALUES (1)");
        Assert.AreEqual(0L, await Count());
        await db.RollbackAsync();
        Assert.AreEqual(0L, await db.QueryScalarAsync($"SELECT COUNT(*) FROM {t}"));

        await db.BeginTransactionAsync();
        await db.ExecuteAsync($"INSERT INTO {t} VALUES (1)");
        await Assert.ThrowsAsync<H2Exception>(() => db.ExecuteAsync($"INSERT INTO {t} VALUES (1)"));
        await db.CommitAsync();
        Assert.AreEqual(1L, await Count());

        await db.ExecuteAsync($"INSERT INTO {t} VALUES (2)");
        Assert.AreEqual(2L, await Count(), "autocommit is back on");

        var abandoned = await Engines.ConnectAsync(version);
        await abandoned.BeginTransactionAsync();
        await abandoned.ExecuteAsync($"INSERT INTO {t} VALUES (3)");
        await abandoned.DisposeAsync();
        Assert.AreEqual(2L, await Count(), "disposing rolls back");
    }

    [TestMethod]
    [DynamicData(nameof(Versions))]
    public async Task LongStatements_CanBeCancelledAndTimeOut(string version)
    {
        await using var db = await Engines.ConnectAsync(version);
        var clock = Stopwatch.StartNew();
        await Assert.ThrowsAsync<TimeoutException>(() => db.QueryScalarAsync(LongQuery, timeout: TimeSpan.FromMilliseconds(500)));
        Assert.IsLessThan(8, clock.Elapsed.TotalSeconds);
        Assert.AreEqual(1, await db.QueryScalarAsync("SELECT 1"));

        await using var statement = await db.PrepareAsync("SELECT COUNT(*) FROM SYSTEM_RANGE(1, ?) A, SYSTEM_RANGE(1, 100000) B WHERE A.X + B.X = 7");
        using (var cts = new CancellationTokenSource(500))
            await Assert.ThrowsAsync<OperationCanceledException>(() => statement.QueryAsync([100_000_000], cancellationToken: cts.Token));
        await using var r = await statement.QueryAsync([1]);
        Assert.IsTrue(await r.ReadAsync());
        Assert.AreEqual(1L, r.GetValue(0), "the same statement works afterwards");
        Assert.IsTrue(db.IsOpen);
    }

    [TestMethod]
    public async Task OverlappingUse_IsRefused()
    {
        await using var db = await Engines.ConnectAsync(Engines.Bundled);
        await using var statement = await db.PrepareAsync(LongQuery);
        using var cts = new CancellationTokenSource();
        var slow = statement.QueryAsync(cancellationToken: cts.Token); // in use as soon as the call returns
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.ExecuteAsync("SELECT 1"));
        await cts.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => slow);
        Assert.AreEqual(1, await db.QueryScalarAsync("SELECT 1"));
    }

    [TestMethod]
    [DynamicData(nameof(Versions))]
    public async Task Login_IsChecked(string version)
    {
        // The first login creates the database with its password, so that must not be the wrong one
        await (await Engines.ConnectAsync(version)).DisposeAsync();
        var wrong = await Assert.ThrowsAsync<H2Exception>(() => Engines.ConnectAsync(version, o => o.Password = "nope"));
        Assert.AreEqual(28000, wrong.ErrorCode);
        await Assert.ThrowsAsync<H2Exception>(() => Engines.ConnectAsync(version, o => o.Database = "other"));
        await using var db = await Engines.ConnectAsync(version, o => o.Settings["LOCK_TIMEOUT"] = "4321");
        Assert.AreEqual(4321, Convert.ToInt32(await db.QueryScalarAsync("SELECT LOCK_TIMEOUT()")));
    }

    [TestMethod]
    public async Task Get_ConvertsNumbersButNeverRounds()
    {
        await using var db = await Engines.ConnectAsync(Engines.Bundled);
        await using var r = await db.QueryAsync("SELECT 5 AS n, 1.5 AS d, CAST(NULL AS INT) AS x, DATE '2024-01-02' AS dt, INTERVAL '90' MINUTE AS iv");
        Assert.IsTrue(await r.ReadAsync());
        Assert.AreEqual(5L, r.Get<long>("N"));
        Assert.AreEqual(5m, r.Get<decimal?>("n"));
        Assert.AreEqual(1.5, r.Get<double>("d"));
        Assert.Throws<InvalidCastException>(() => r.Get<int>("d"));
        Assert.IsNull(r.Get<int?>("x"));
        Assert.Throws<InvalidCastException>(() => r.Get<int>("x"));
        Assert.AreEqual(new DateTime(2024, 1, 2), r.Get<DateTime>("dt"));
        Assert.AreEqual(TimeSpan.FromMinutes(90), r.Get<TimeSpan>("iv"));
        Assert.Throws<ArgumentException>(() => r.GetOrdinal("nope"));
    }
}
