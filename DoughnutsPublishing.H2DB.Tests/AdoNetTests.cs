using System.Data;
using System.Data.Common;
using DoughnutsPublishing.H2DB.Data;

namespace DoughnutsPublishing.H2DB.Tests;

[TestClass]
public class AdoNetTests
{
    internal static async Task<H2DbConnectionStringBuilder> StringAsync()
    {
        var o = await Engines.OptionsAsync(Engines.Bundled);
        return new H2DbConnectionStringBuilder { Server = o.Server, Port = o.Port, Database = o.Database, User = o.User, Password = o.Password, Create = true };
    }

    private static async Task<H2DbConnection> OpenAsync(Action<H2DbConnectionStringBuilder>? configure = null)
    {
        var builder = await StringAsync();
        configure?.Invoke(builder);
        var connection = new H2DbConnection(builder.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    private static async Task<int> RunAsync(H2DbConnection db, string sql, params (string, object?)[] parameters)
    {
        await using var command = db.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        return await command.ExecuteNonQueryAsync();
    }

    private static async Task<object?> ScalarAsync(H2DbConnection db, string sql, params (string, object?)[] parameters)
    {
        await using var command = db.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        return await command.ExecuteScalarAsync();
    }

    [TestMethod]
    [DataRow("SELECT @a, @b, @a", "SELECT ?1, ?2, ?1", "a,b")]
    [DataRow("SELECT '@a', \"@a\", $$@a$$ -- @a\n, @b /* @a */", "SELECT '@a', \"@a\", $$@a$$ -- @a\n, ?1 /* @a */", "b")]
    [DataRow("SELECT 'it''s @a', @p_1", "SELECT 'it''s @a', ?1", "p_1")]
    [DataRow("SELECT ?, 'x", "SELECT ?, 'x", "")]
    [DataRow("SELECT @a // @b", "SELECT ?1 // @b", "a")]
    [DataRow("SELECT a@b, 4/2-1", "SELECT a@b, 4/2-1", "")]
    public void NamedParameters_AreNumbered(string sql, string expected, string names)
    {
        var (text, found) = ParameterSql.Rewrite(sql);
        Assert.AreEqual(expected, text);
        Assert.AreEqual(names, string.Join(',', found));
    }

    [TestMethod]
    public async Task Command_ReadsAndWrites()
    {
        await using var db = await OpenAsync();
        var t = Engines.NewName();
        await RunAsync(db, $"CREATE TABLE {t}(ID INT PRIMARY KEY, NAME VARCHAR(50), DATA BLOB)");
        var data = Enumerable.Range(0, 300_000).Select(i => (byte)i).ToArray();
        Assert.AreEqual(1, await RunAsync(db, $"INSERT INTO {t} VALUES (@id, @name, @data)", ("@data", data), ("name", "one"), ("@id", 1)));
        Assert.AreEqual(1, await RunAsync(db, $"INSERT INTO {t} VALUES (?, ?, ?)", ("", 2), ("", null), ("", DBNull.Value)));

        await using var command = db.CreateCommand();
        command.CommandText = $"SELECT * FROM {t} ORDER BY ID";
        await using var reader = await command.ExecuteReaderAsync();
        Assert.IsTrue(reader.HasRows);
        Assert.IsTrue(await reader.ReadAsync());
        Assert.IsTrue(reader.HasRows);
        Assert.AreEqual(3, reader.FieldCount);
        Assert.AreEqual(1, reader.GetInt32(0));
        Assert.AreEqual(1L, reader.GetInt64(0));
        Assert.AreEqual("one", reader["name"]);
        CollectionAssert.AreEqual(data, reader.GetFieldValue<byte[]>(2));
        Assert.AreEqual(typeof(byte[]), reader.GetFieldType(2));
        Assert.IsTrue(await reader.ReadAsync());
        Assert.IsTrue(await reader.IsDBNullAsync(1));
        Assert.AreEqual(DBNull.Value, reader[1]);
        Assert.IsNull(reader.GetFieldValue<int?>(1));
        Assert.ThrowsExactly<InvalidCastException>(() => reader.GetString(1));
        Assert.ThrowsExactly<IndexOutOfRangeException>(() => reader.GetOrdinal("nope"));
        Assert.IsFalse(await reader.ReadAsync());
    }

    [TestMethod]
    public async Task Synchronous_MembersWork()
    {
        using var db = new H2DbConnection((await StringAsync()).ConnectionString);
        db.Open();
        StringAssert.StartsWith(db.ServerVersion, "2.");
        using var command = db.CreateCommand();
        command.CommandText = "SELECT X FROM SYSTEM_RANGE(1, 600)";
        using (var reader = command.ExecuteReader(CommandBehavior.CloseConnection))
        {
            var sum = 0L;
            while (reader.Read()) sum += reader.GetInt64(0);
            Assert.AreEqual(180_300L, sum);
        }
        Assert.AreEqual(ConnectionState.Closed, db.State);
    }

    [TestMethod]
    public async Task Transaction_CommitsRollsBackAndSavepoints()
    {
        await using var db = await OpenAsync();
        await using var other = await OpenAsync();
        var t = Engines.NewName();
        await RunAsync(db, $"CREATE TABLE {t}(ID INT PRIMARY KEY)");
        await using (var tx = await db.BeginTransactionAsync())
        {
            await RunAsync(db, $"INSERT INTO {t} VALUES 1");
            await tx.SaveAsync("a b");
            await RunAsync(db, $"INSERT INTO {t} VALUES 2");
            await tx.RollbackAsync("a b");
            Assert.AreEqual(0L, await ScalarAsync(other, $"SELECT COUNT(*) FROM {t}"));
            await tx.CommitAsync();
        }
        await using (await db.BeginTransactionAsync()) await RunAsync(db, $"INSERT INTO {t} VALUES 3"); // not committed
        Assert.AreEqual(1L, await ScalarAsync(other, $"SELECT COUNT(*) FROM {t}"));

        await using (var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            Assert.AreEqual("SERIALIZABLE", await ScalarAsync(db, "SELECT ISOLATION_LEVEL FROM INFORMATION_SCHEMA.SESSIONS WHERE SESSION_ID = SESSION_ID()"));
            await tx.CommitAsync();
        }
        Assert.AreEqual("READ COMMITTED", await ScalarAsync(db, "SELECT ISOLATION_LEVEL FROM INFORMATION_SCHEMA.SESSIONS WHERE SESSION_ID = SESSION_ID()"));
    }

    [TestMethod]
    public async Task Pool_ReusesConnections_AndRollsBack()
    {
        var pool = await StringAsync();
        pool.MaxPoolSize = 1; // a pool of its own
        var t = Engines.NewName();
        object? first;
        await using (var db = new H2DbConnection(pool.ConnectionString))
        {
            await db.OpenAsync();
            first = await ScalarAsync(db, "SELECT SESSION_ID()");
            await RunAsync(db, $"CREATE TABLE {t}(ID INT)");
            await db.BeginTransactionAsync();
            await RunAsync(db, $"INSERT INTO {t} VALUES 1");
        }
        await using (var db = new H2DbConnection(pool.ConnectionString))
        {
            await db.OpenAsync();
            Assert.AreEqual(first, await ScalarAsync(db, "SELECT SESSION_ID()"));
            Assert.AreEqual(0L, await ScalarAsync(db, $"SELECT COUNT(*) FROM {t}"));
            await H2DbConnection.ClearPoolAsync(db); // so it isn't kept
        }
        await using (var db = new H2DbConnection(pool.ConnectionString))
        {
            await db.OpenAsync();
            Assert.AreNotEqual(first, await ScalarAsync(db, "SELECT SESSION_ID()"));
        }
    }

    [TestMethod]
    public async Task Pool_ReplacesConnectionsTheServerClosed()
    {
        var pool = await StringAsync();
        pool.MaxPoolSize = 2;
        await using var admin = await OpenAsync();
        await using var db = new H2DbConnection(pool.ConnectionString);
        await db.OpenAsync();
        var session = await ScalarAsync(db, "SELECT SESSION_ID()");
        await ScalarAsync(admin, "SELECT ABORT_SESSION(@s)", ("s", session));
        var error = await Assert.ThrowsAsync<DbException>(() => ScalarAsync(db, "SELECT 1"));
        Assert.IsTrue(error.IsTransient, error.ToString());
        await db.CloseAsync();
        await db.OpenAsync();
        Assert.AreEqual(1, await ScalarAsync(db, "SELECT 1"));
    }

    [TestMethod]
    public async Task Pool_LimitsConnections()
    {
        var pool = await StringAsync();
        pool.MaxPoolSize = 3;
        pool["Connect Timeout"] = 1;
        var open = new List<H2DbConnection>();
        for (var i = 0; i < 3; i++)
        {
            open.Add(new H2DbConnection(pool.ConnectionString));
            await open[i].OpenAsync();
        }
        await using var extra = new H2DbConnection(pool.ConnectionString);
        await Assert.ThrowsExactlyAsync<TimeoutException>(() => extra.OpenAsync());
        Assert.AreEqual(ConnectionState.Closed, extra.State);
        await open[0].DisposeAsync();
        await extra.OpenAsync();
        foreach (var c in open) await c.DisposeAsync();
    }

    [TestMethod]
    public async Task Errors_CarrySqlState()
    {
        await using var db = await OpenAsync();
        var missing = await Assert.ThrowsExactlyAsync<H2DbException>(() => ScalarAsync(db, "SELECT * FROM NOPE_" + Engines.NewName()));
        Assert.AreEqual("42S02", missing.SqlState);
        Assert.IsFalse(missing.IsTransient);
        var t = Engines.NewName();
        await RunAsync(db, $"CREATE TABLE {t}(ID INT PRIMARY KEY)");
        await RunAsync(db, $"INSERT INTO {t} VALUES 1");
        var duplicate = await Assert.ThrowsExactlyAsync<H2DbException>(() => RunAsync(db, $"INSERT INTO {t} VALUES 1"));
        Assert.AreEqual("23505", duplicate.SqlState);

        await using var other = await OpenAsync();
        await using var tx = await db.BeginTransactionAsync();
        await RunAsync(db, $"UPDATE {t} SET ID = 2");
        await RunAsync(other, "SET LOCK_TIMEOUT 100");
        var locked = await Assert.ThrowsExactlyAsync<H2DbException>(() => RunAsync(other, $"UPDATE {t} SET ID = 3"));
        Assert.IsTrue(locked.IsTransient, $"{locked.Number}");
        await RunAsync(other, "SET LOCK_TIMEOUT 2000");
    }

    [TestMethod]
    public async Task Command_TimesOutAndCancels()
    {
        const string slow = "SELECT COUNT(*) FROM SYSTEM_RANGE(1, 100000000) A, SYSTEM_RANGE(1, 100000) B WHERE A.X + B.X = 7";
        await using var db = await OpenAsync();
        await using var command = db.CreateCommand();
        command.CommandText = slow;
        command.CommandTimeout = 1;
        await Assert.ThrowsExactlyAsync<TimeoutException>(() => command.ExecuteScalarAsync());
        command.CommandTimeout = 0;
        using var cancel = new CancellationTokenSource(300);
        await Assert.ThrowsAsync<OperationCanceledException>(() => command.ExecuteScalarAsync(cancel.Token));
        Assert.AreEqual(1, await ScalarAsync(db, "SELECT 1"));
    }
}
