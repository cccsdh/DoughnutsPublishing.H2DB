import java.io.BufferedReader;
import java.io.InputStreamReader;
import java.io.PrintStream;
import java.nio.charset.StandardCharsets;
import org.h2.tools.Server;

/**
 * Serves one database on a free local port until standard input closes, which happens when the .NET process that started it
 * ends for any reason.
 *
 * Input: line 1 is the secret that stands in for the database name, line 2 the database path. They are not command-line
 * arguments because other users can read those. Output: "READY port" or "ERROR message".
 */
public final class H2Launcher {
    public static void main(String[] args) throws Exception {
        PrintStream out = new PrintStream(System.out, true, "UTF-8");
        BufferedReader in = new BufferedReader(new InputStreamReader(System.in, StandardCharsets.UTF_8));
        // Read by H2 when its classes load
        System.setProperty("h2.bindAddress", "127.0.0.1");
        Server server;
        try {
            String key = in.readLine();
            String path = in.readLine();
            if (path == null) return;
            // Creation is allowed here and decided per connection: nobody can connect without the secret
            server = Server.createTcpServer("-tcpPort", "0", "-tcpDaemon", "-ifNotExists", "-key", key, path).start();
        } catch (Exception e) {
            out.println("ERROR " + String.valueOf(e.getMessage()).replaceAll("[\\r\\n]+", " "));
            return;
        }
        out.println("READY " + server.getPort());

        while (in.readLine() != null) { }

        // A statement that will not stop must not keep the process alive. H2 recovers from an abrupt end.
        Thread watchdog = new Thread(() -> {
            try { Thread.sleep(10000); } catch (InterruptedException e) { }
            Runtime.getRuntime().halt(1);
        });
        watchdog.setDaemon(true);
        watchdog.start();
        server.stop();
        System.exit(0);
    }
}
