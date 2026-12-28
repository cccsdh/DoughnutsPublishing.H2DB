using System.Text;

namespace DoughnutsPublishing.H2DB.Data;

/// <summary>Turns <c>@name</c> placeholders into H2's numbered ones (<c>?1</c>), leaving literals, quoted names and comments alone.</summary>
internal static class ParameterSql
{
    /// <returns>The SQL to send, and for each number the name it stands for.</returns>
    public static (string Sql, IReadOnlyList<string> Names) Rewrite(string sql)
    {
        if (!sql.Contains('@')) return (sql, []);
        var names = new List<string>();
        var sb = new StringBuilder(sql.Length);
        for (var i = 0; i < sql.Length;)
        {
            var end = SkipVerbatim(sql, i);
            if (end > i)
            {
                sb.Append(sql, i, end - i);
                i = end;
            }
            else if (sql[i] == '@' && i + 1 < sql.Length && IsNameChar(sql[i + 1]) && (i == 0 || !IsNameChar(sql[i - 1])))
            {
                var stop = i + 1;
                while (stop < sql.Length && IsNameChar(sql[stop])) stop++;
                var name = sql[(i + 1)..stop];
                var number = names.IndexOf(name);
                if (number < 0) { names.Add(name); number = names.Count - 1; }
                sb.Append('?').Append(number + 1);
                i = stop;
            }
            else
            {
                sb.Append(sql[i++]);
            }
        }
        return (sb.ToString(), names);
    }

    private static bool IsNameChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    // The end of the literal, quoted name or comment that starts at i, or i when none does
    private static int SkipVerbatim(string sql, int i)
    {
        switch (sql[i])
        {
            case '\'' or '"':
                // A doubled quote ends one stretch and starts the next, which comes to the same thing
                return End(sql.IndexOf(sql[i], i + 1), 1);
            case '-' when At(i + 1, '-'):
            case '/' when At(i + 1, '/'):
                return End(sql.IndexOf('\n', i), 1);
            case '/' when At(i + 1, '*'):
                return End(sql.IndexOf("*/", i + 2, StringComparison.Ordinal), 2);
            case '$' when At(i + 1, '$'):
                return End(sql.IndexOf("$$", i + 2, StringComparison.Ordinal), 2);
            default:
                return i;
        }
        bool At(int index, char c) => index < sql.Length && sql[index] == c;
        int End(int found, int length) => found < 0 ? sql.Length : found + length;
    }
}
