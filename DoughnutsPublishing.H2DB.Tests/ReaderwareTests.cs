using System.Security.Cryptography;
using System.Text;

namespace DoughnutsPublishing.H2DB.Tests;

/// <summary>
/// Real data: the default test database, a Readerware book library. Expected values come from the engine, not from this file,
/// so a newer copy of the library works too. Changes are rolled back, because other tests share the database.
/// </summary>
[TestClass]
public class ReaderwareTests
{
    private static async Task<H2Connection> ConnectAsync(int? fetchSize = null)
    {
        if (Engines.DefaultDatabase == null) Assert.Inconclusive("This machine has no default test database; see build/testdb/convert.sh.");
        return await Engines.ConnectAsync(Engines.Bundled, o => o.FetchSize = fetchSize ?? o.FetchSize);
    }

    private static async Task<List<object?[]>> RowsAsync(H2Connection db, string sql, params object?[] parameters)
    {
        await using var r = await db.QueryAsync(sql, parameters);
        var rows = new List<object?[]>();
        while (await r.ReadAsync()) rows.Add(r.GetValues());
        return rows;
    }

    [TestMethod]
    public async Task EveryTable_ReadsCompletely()
    {
        await using var db = await ConnectAsync();
        var tables = await RowsAsync(db, "SELECT table_name FROM information_schema.tables WHERE table_schema = 'PUBLIC' AND NOT REGEXP_LIKE(table_name, '^T[0-9A-F]{32}$')");
        Assert.IsGreaterThan(20, tables.Count);
        foreach (var table in tables.Select(t => (string)t[0]!))
        {
            var expected = await db.QueryScalarAsync($"SELECT COUNT(*) FROM \"{table}\"");
            Assert.AreEqual(expected, (long)(await RowsAsync(db, $"SELECT * FROM \"{table}\"")).Count, table);
        }
    }

    [TestMethod]
    [DataRow("THUMB_IMAGES")]
    [DataRow("FULL_IMAGES")]
    public async Task Images_ArriveUnchanged(string table)
    {
        await using var db = await ConnectAsync(fetchSize: 20);
        await using var r = await db.QueryAsync($"SELECT rowkey, image_data, HASH('SHA-256', image_data) FROM {table}");
        var count = 0;
        for (; await r.ReadAsync(); count++)
            CollectionAssert.AreEqual(r.Get<byte[]>(2), SHA256.HashData(r.Get<byte[]>(1)), $"{table} {r.GetValue(0)}");
        Assert.IsGreaterThan(100, count);
    }

    [TestMethod]
    public async Task Text_ArrivesUnchanged()
    {
        await using var db = await ConnectAsync();
        await using var r = await db.QueryAsync("SELECT rowkey, title, HASH('SHA-256', STRINGTOUTF8(title)), product_info, HASH('SHA-256', STRINGTOUTF8(product_info)) FROM readerware");
        int longest = 0, accented = 0;
        while (await r.ReadAsync())
            for (var i = 1; i <= 3; i += 2)
            {
                if (r.IsNull(i)) continue;
                var text = r.Get<string>(i);
                CollectionAssert.AreEqual(r.Get<byte[]>(i + 1), SHA256.HashData(Encoding.UTF8.GetBytes(text)), $"book {r.GetValue(0)}");
                longest = Math.Max(longest, text.Length);
                if (text.Any(c => c > 127)) accented++;
            }
        Assert.IsGreaterThan(4096, longest);
        Assert.IsGreaterThan(0, accented);
    }

    [TestMethod]
    public async Task DatesAndPrices_MatchTheEnginesOwnFigures()
    {
        await using var db = await ConnectAsync();
        var rows = await RowsAsync(db, "SELECT release_date, CAST(release_date AS VARCHAR), list_price, pages FROM readerware");
        foreach (var row in rows) Assert.AreEqual(row[1], (row[0] as DateOnly?)?.ToString("yyyy-MM-dd"));
        var engine = (await RowsAsync(db, "SELECT SUM(list_price), SUM(pages), MIN(release_date), COUNT(release_date) FROM readerware"))[0];
        Assert.AreEqual(Convert.ToDecimal(engine[0]), rows.Sum(r => (decimal)r[2]!));
        Assert.AreEqual(Convert.ToInt64(engine[1]), rows.Sum(r => Convert.ToInt64(r[3])));
        Assert.AreEqual(engine[2], rows.Min(r => (DateOnly?)r[0]));
        Assert.AreEqual(engine[3], (long)rows.Count(r => r[0] != null));
    }

    [TestMethod]
    public async Task JoinsAndSearches_FindTheSameBooks()
    {
        await using var db = await ConnectAsync();
        var books = await RowsAsync(db, """
            SELECT b.rowkey, b.title, c.name, p.listitem, COUNT(ch.rowkey)
            FROM readerware b
            JOIN contributor c ON c.rowkey = b.author
            JOIN publisher_list p ON p.rowkey = b.publisher
            JOIN readerware_volumes v ON v.book_id = b.rowkey
            JOIN readerware_chapters ch ON ch.vol_id = v.rowkey
            GROUP BY b.rowkey, b.title, c.name, p.listitem ORDER BY b.rowkey
            """);
        Assert.IsGreaterThan(100, books.Count);
        await using var search = await db.PrepareAsync("SELECT b.rowkey FROM readerware b JOIN contributor c ON c.rowkey = b.author WHERE b.title = ? AND c.name = ?");
        foreach (var book in books.Take(50))
        {
            // The columns ignore case
            await using var r = await search.QueryAsync([((string)book[1]!).ToUpperInvariant(), ((string)book[2]!).ToLowerInvariant()]);
            var found = new List<object?>();
            while (await r.ReadAsync()) found.Add(r.GetValue(0));
            CollectionAssert.Contains(found, book[0]);
        }
    }

    [TestMethod]
    public async Task Changes_FollowKeysAndRollBack()
    {
        await using var db = await ConnectAsync();
        var before = (await RowsAsync(db, "SELECT COUNT(*), MAX(rowkey) FROM contributor"))[0];
        var book = (await RowsAsync(db, "SELECT b.rowkey, b.title FROM readerware b JOIN readerware_volumes v ON v.book_id = b.rowkey ORDER BY 1 FETCH FIRST ROW ONLY"))[0];
        await db.BeginTransactionAsync();
        try
        {
            await using (var r = await db.QueryAsync("SELECT rowkey FROM FINAL TABLE (INSERT INTO contributor (name, favorite, image_data) VALUES (?, ?, ?))", ["Ünïcode Author", true, new byte[] { 0xff, 0xd8 }]))
            {
                Assert.IsTrue(await r.ReadAsync());
                Assert.IsGreaterThan((long)before[1]!, r.Get<long>(0), "new keys continue after the converted ones");
            }
            Assert.AreEqual(1L, await db.ExecuteAsync("UPDATE readerware SET title = ? WHERE rowkey = ?", ["Changed", book[0]]));
            Assert.AreEqual("Changed", await db.QueryScalarAsync("SELECT title FROM readerware WHERE rowkey = ?", [book[0]]));
            var ex = await Assert.ThrowsAsync<H2Exception>(() => db.ExecuteAsync("DELETE FROM readerware WHERE rowkey = ?", [book[0]]));
            Assert.AreEqual("23503", ex.SqlState);
        }
        finally { await db.RollbackAsync(); }
        Assert.AreEqual(before[0], await db.QueryScalarAsync("SELECT COUNT(*) FROM contributor"));
        Assert.AreEqual(book[1], await db.QueryScalarAsync("SELECT title FROM readerware WHERE rowkey = ?", [book[0]]));
    }
}
