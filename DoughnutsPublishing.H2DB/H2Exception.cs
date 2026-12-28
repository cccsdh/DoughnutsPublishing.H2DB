namespace DoughnutsPublishing.H2DB;

/// <summary>An error reported by the H2 server.</summary>
public sealed class H2Exception : Exception
{
    internal H2Exception(string? sqlState, string message, string? sql, int errorCode, string? serverStackTrace) : base(message)
    {
        SqlState = sqlState ?? string.Empty;
        ErrorCode = errorCode;
        Sql = sql;
        ServerStackTrace = serverStackTrace;
    }

    /// <summary>Five-character SQLSTATE, e.g. 42S02 when a table does not exist.</summary>
    public string SqlState { get; }

    /// <summary>H2's own error number, e.g. 42102. See org.h2.api.ErrorCode in the H2 documentation.</summary>
    public int ErrorCode { get; }

    /// <summary>The SQL that failed, when the server supplied it.</summary>
    public string? Sql { get; }

    /// <summary>The Java stack trace sent by the server, for diagnosing problems in the engine itself.</summary>
    public string? ServerStackTrace { get; }
}

/// <summary>The server sent something the driver does not understand. The connection can no longer be used.</summary>
public sealed class H2ProtocolException(string message) : IOException(message);
