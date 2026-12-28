using System.Data.Common;
using System.Net.Sockets;

namespace DoughnutsPublishing.H2DB.Data;

/// <summary>An error from the H2 server or the connection to it. <see cref="Exception.InnerException"/> is the driver's own exception.</summary>
public sealed class H2DbException : DbException
{
    // From org.h2.api.ErrorCode: deadlock, lock timeout, a row changed by another transaction, connection broken, database
    // already closed or closing, general I/O error of the connection.
    private static readonly HashSet<int> Transient = [40001, 50200, 90131, 90067, 90098, 90121];

    private readonly string? _sqlState;

    internal H2DbException(H2Exception inner) : base(inner.Message, inner)
    {
        _sqlState = inner.SqlState;
        Number = inner.ErrorCode;
    }

    internal H2DbException(Exception inner) : base(inner.Message, inner)
    {
        _sqlState = "08006";
        ConnectionLost = true;
    }

    /// <summary>H2's own error number, e.g. 23505 for a duplicate key; 0 when the connection failed.</summary>
    public int Number { get; }

    public override string? SqlState => _sqlState;

    internal bool ConnectionLost { get; }

    /// <summary>True for errors that may not happen again: deadlocks, lock timeouts and lost connections.</summary>
    public override bool IsTransient => ConnectionLost || Transient.Contains(Number);

    /// <summary>The ADO.NET form of a driver exception, or null when it should be thrown as it is.</summary>
    internal static H2DbException? Wrap(Exception ex) => ex switch
    {
        H2Exception h2 => new H2DbException(h2),
        IOException or SocketException => new H2DbException(ex),
        _ => null
    };
}
