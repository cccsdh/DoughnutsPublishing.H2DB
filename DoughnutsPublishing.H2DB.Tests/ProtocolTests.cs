using System.Net;
using System.Net.Sockets;
using System.Text;
using DoughnutsPublishing.H2DB.Protocol;

namespace DoughnutsPublishing.H2DB.Tests;

[TestClass]
public class ProtocolTests
{
    private static async Task<byte[]> Bytes(Action<H2Writer> write)
    {
        var stream = new MemoryStream();
        var w = new H2Writer(stream);
        write(w);
        await w.FlushAsync(default);
        return stream.ToArray();
    }

    private static H2Reader Reader(params byte[] bytes) => new(new MemoryStream(bytes));

    [TestMethod]
    public async Task Primitives_AreBigEndian()
    {
        CollectionAssert.AreEqual(new byte[] { 0, 0, 1, 2 }, await Bytes(w => w.Int32(0x102)));
        CollectionAssert.AreEqual(new byte[] { 0, 0, 0, 0, 0, 0, 1, 2 }, await Bytes(w => w.Int64(0x102)));
        CollectionAssert.AreEqual(new byte[] { 0, 0, 0, 2, 0, 0x41, 0x20, 0xAC }, await Bytes(w => w.String("A€")));
        CollectionAssert.AreEqual(new byte[] { 255, 255, 255, 255 }, await Bytes(w => w.String(null)));
        Assert.AreEqual("A€", await Reader(0, 0, 0, 2, 0, 0x41, 0x20, 0xAC).StringAsync());
        Assert.IsNull(await Reader(255, 255, 255, 255).StringAsync());
    }

    [TestMethod]
    public void PasswordHash_IsSha256OfUserAndPassword()
    {
        // printf 'SA@secret' | iconv -t UTF-16BE | sha256sum
        Assert.AreEqual(Expected, Convert.ToHexStringLower(H2Auth.HashPassword("sa", "secret")));
        Assert.IsEmpty(H2Auth.HashPassword("", ""));
    }
    private const string Expected = "c6cb314c54ff5e93fdae287cd6ee3ec88dd7021488b42895f1ae50687bf48211";

    [TestMethod]
    public async Task ClobEncoding_HasNoContinuationMarkers()
    {
        var text = "aé€\uD83D\uDE00\uDC00";
        var bytes = await Bytes(w => w.ClobChars(text));
        CollectionAssert.AreEqual(new byte[] { 0x61, 0xC3, 0x29, 0xE2, 0x02, 0x2C }, bytes[..6]);
        Assert.AreEqual(text, await Reader(bytes).ClobCharsAsync(text.Length));
    }

    [TestMethod]
    public async Task ValueCodesAndTypeCodes_AreDifferentTables()
    {
        // 26 is an interval as a value, but INTERVAL YEAR as a type; 27 is a row, but INTERVAL MONTH
        var value = await H2ValueCodec.ReadAsync(Reader(0, 0, 0, 26, 0, 0, 0, 0, 0, 0, 0, 0, 7), null);
        Assert.AreEqual(new H2Interval(H2IntervalQualifier.Year, false, 7, 0), value);
        Assert.AreEqual(H2Type.IntervalMonth, (await H2ValueCodec.ReadTypeAsync(Reader(0, 0, 0, 27, 2))).Type);
        Assert.AreEqual(H2Type.DecFloat, (await H2ValueCodec.ReadTypeAsync(Reader(0, 0, 0, 43, 0, 0, 0, 9))).Type);
    }

    [TestMethod]
    public async Task CorruptData_IsRejectedWithoutHugeAllocations()
    {
        await Assert.ThrowsAsync<H2ProtocolException>(async () => await H2ValueCodec.ReadAsync(Reader(0, 0, 0, 99), null));
        await Assert.ThrowsAsync<H2ProtocolException>(async () => await Reader(255, 0, 0, 0).StringAsync());
        await Assert.ThrowsAsync<EndOfStreamException>(async () => await Reader(0x20, 0, 0, 0, 1).BytesAsync());
    }

    [TestMethod]
    [DataRow("1.50", "1.50")]
    [DataRow("-0.001", "-0.001")]
    [DataRow("1E+5", "100000")]
    [DataRow("0E-40", "0.0000000000000000000000000000")]
    [DataRow("79228162514264337593543950335", "79228162514264337593543950335")]
    [DataRow("-7.9228162514264337593543950335", "-7.9228162514264337593543950335")]
    [DataRow("1.00000000000000000000000000000000000", "1.0000000000000000000000000000")]
    [DataRow("79228162514264337593543950336", null)]
    [DataRow("0.12345678901234567890123456789", null)]
    [DataRow("1E+40", null)]
    [DataRow("1E-40", null)]
    [DataRow("NaN", null)]
    [DataRow("-Infinity", null)]
    public void Numeric_ConvertsExactlyOrNotAtAll(string text, string? expected)
    {
        Assert.AreEqual(expected != null, RawNumeric.TryToDecimal(text, out var value));
        if (expected != null) Assert.AreEqual(expected, value.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [TestMethod]
    public void ConnectionStrings_AreParsed()
    {
        var o = H2ConnectionOptions.Parse("Server=db;Port=1;Database=~/x;User Id=me;Password='a;b';Ssl=true;MODE=PostgreSQL;CommandTimeout=5");
        Assert.AreEqual(("db", 1, "~/x", "me", "a;b", true), (o.Server, o.Port, o.Database, o.User, o.Password, o.Ssl));
        Assert.AreEqual("PostgreSQL", o.Settings["mode"]);
        Assert.AreEqual(TimeSpan.FromSeconds(5), o.CommandTimeout);
        Assert.DoesNotContain("a;b", o.ToString());

        o = H2ConnectionOptions.Parse(@"jdbc:h2:ssl://[::1]:9/~/x;USER=sa;PASSWORD=p\;q;IFEXISTS=TRUE;MODE=DB2");
        Assert.AreEqual(("::1", 9, "~/x", "sa", "p;q", true, false), (o.Server, o.Port, o.Database, o.User, o.Password, o.Ssl, o.Create));
        Assert.AreEqual("DB2", o.Settings["MODE"]);
        Assert.AreEqual(9092, H2ConnectionOptions.Parse("jdbc:h2:tcp://h/mem:x").Port);
        Assert.AreEqual("C:/data/x", H2ConnectionOptions.Parse("jdbc:h2:file:C:/data/x").File);
        Assert.AreEqual("~/x", H2ConnectionOptions.Parse("jdbc:h2:~/x").File);
        Assert.IsTrue(H2ConnectionOptions.Parse(@"File=C:\a b;Create=yes").Create);

        foreach (var bad in new[] { "User=sa", "File=a;Database=b", "Database=a;Port=x", "Database=a;Port=0", "Database=a;Ssl=maybe", "jdbc:h2:mem:x", "jdbc:h2:tcp://h" })
            Assert.Throws<ArgumentException>(() => H2ConnectionOptions.Parse(bad), bad);
    }

    /// <summary>
    /// H2 can refuse a login while the driver is still sending; the connection is then reset and the reason can get lost.
    /// </summary>
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task RefusedLogin_IsExplainedEvenWhenTheConnectionIsReset(bool explains)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var server = Task.Run(async () =>
        {
            using (var first = await AcceptLogin())
                first.Client.Close(0); // reset
            using var second = await AcceptLogin();
            if (explains)
                await second.GetStream().WriteAsync(await Bytes(w =>
                {
                    w.Int32(0);
                    w.String("28000");
                    w.String("Wrong user name or password");
                    w.String(null);
                    w.Int32(28000);
                    w.String("trace");
                }));
        });

        var options = new H2ConnectionOptions { Server = "127.0.0.1", Port = ((IPEndPoint)listener.LocalEndpoint).Port, Database = "x", User = "sa" };
        if (explains) Assert.AreEqual(28000, (await Assert.ThrowsAsync<H2Exception>(() => H2Connection.OpenAsync(options))).ErrorCode);
        else await Assert.ThrowsAsync<IOException>(() => H2Connection.OpenAsync(options));
        await server.WaitAsync(TimeSpan.FromSeconds(10));

        async Task<TcpClient> AcceptLogin()
        {
            var client = await listener.AcceptTcpClientAsync();
            var r = new H2Reader(client.GetStream());
            await r.Int64Async(); // versions
            for (var i = 0; i < 3; i++) await r.StringAsync();
            await r.BytesAsync();
            await r.BytesAsync();
            for (var i = await r.Int32Async() * 2; i > 0; i--) await r.StringAsync();
            await client.GetStream().WriteAsync(await Bytes(w => { w.Int32(1); w.Int32(20); }));
            return client;
        }
    }
}
