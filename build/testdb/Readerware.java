import java.io.*;
import java.math.BigDecimal;
import java.sql.*;
import java.util.*;

/** export: writes the tables named in args to a file. verify: compares every cell of those tables with the H2 copy. */
public class Readerware {
    public static void main(String[] args) throws Exception {
        Class.forName("org.hsqldb.jdbcDriver");
        try (Connection source = DriverManager.getConnection("jdbc:hsqldb:file:" + args[1], "SA", "")) {
            List<String> tables = Arrays.asList(args).subList(3, args.length);
            if (args[0].equals("export")) export(source, args[2], tables); else verify(source, args[2], tables);
            source.createStatement().execute("SHUTDOWN");
        }
    }

    static ResultSet rows(Connection c, String table) throws SQLException {
        return c.createStatement().executeQuery("SELECT * FROM " + table + " ORDER BY 1");
    }

    static void export(Connection source, String file, List<String> tables) throws Exception {
        try (DataOutputStream out = new DataOutputStream(new BufferedOutputStream(new FileOutputStream(file)))) {
            for (String table : tables) {
                ResultSet r = rows(source, table);
                int columns = r.getMetaData().getColumnCount();
                while (r.next()) {
                    out.writeByte(1);
                    for (int i = 1; i <= columns; i++) {
                        Object v = r.getObject(i);
                        byte[] b = v == null ? null : v instanceof byte[] x ? x : v.toString().getBytes("UTF-8");
                        out.writeInt(b == null ? -1 : b.length);
                        if (b != null) out.write(b);
                    }
                }
                out.writeByte(0);
            }
        }
    }

    static void verify(Connection source, String h2File, List<String> tables) throws Exception {
        long cells = 0, total = 0, different = 0;
        try (Connection copy = DriverManager.getConnection("jdbc:h2:file:" + h2File + ";IFEXISTS=TRUE;ACCESS_MODE_DATA=r", "SA", "")) {
            for (String table : tables) {
                ResultSet a = rows(source, table), b = rows(copy, table);
                int columns = a.getMetaData().getColumnCount();
                if (columns != b.getMetaData().getColumnCount()) throw new IllegalStateException(table + ": column count");
                long rows = 0;
                while (true) {
                    boolean more = a.next();
                    if (more != b.next()) throw new IllegalStateException(table + ": row count");
                    if (!more) break;
                    rows++;
                    for (int i = 1; i <= columns; i++, cells++) {
                        String name = a.getMetaData().getColumnName(i);
                        if (!name.equals(b.getMetaData().getColumnName(i))) throw new IllegalStateException(table + ": column " + name);
                        Object x = a.getObject(i);
                        // As LocalDate: H2's java.sql.Date can be a day early for dates before time zones were standardized
                        Object y = x instanceof java.sql.Date ? b.getObject(i, java.time.LocalDate.class) : b.getObject(i);
                        if (!same(x, y) && different++ < 10) System.out.println("DIFFERENT " + table + "." + name + " row " + a.getObject(1));
                    }
                }
                total += rows;
                System.out.println(table + " " + rows);
            }
        }
        System.out.println(total + " rows, " + cells + " cells compared, " + different + " different");
        if (different > 0) System.exit(1);
    }

    static boolean same(Object a, Object b) {
        if (a == null || b == null) return a == b;
        if (a instanceof byte[] x) return b instanceof byte[] y && Arrays.equals(x, y);
        if (a instanceof BigDecimal x) return b instanceof BigDecimal y && x.compareTo(y) == 0;
        if (a instanceof java.sql.Date) return b != null && a.toString().equals(b.toString());
        return a.equals(b);
    }
}
