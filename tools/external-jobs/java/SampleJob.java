import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.LinkedHashMap;
import java.util.Map;

/**
 * Minimal RanScheduler Java process-mode job.
 *
 * Build (JDK 17+), from this directory:
 *   javac SampleJob.java
 *   jar --create --file sample-job.jar --main-class SampleJob SampleJob.class
 *
 * Add in the CLI:
 *   rs task add --name java-hello --cron "0/30 * * * * ?" --type java \
 *     --jar D:/path/to/sample-job.jar
 *
 * The engine invokes:
 *   java -jar sample-job.jar --request request.json --result result.json
 *
 * Note: this is process mode; every firing starts a JVM (~0.5-2s). Frequent
 * Java jobs should later move to the long-lived JVM sidecar described in
 * docs/EXTERNAL_JOBS.md.
 */
public class SampleJob {
    public static void main(String[] args) throws IOException {
        String requestPath = null;
        String resultPath = null;
        for (int i = 0; i < args.length - 1; i++) {
            if ("--request".equals(args[i])) requestPath = args[i + 1];
            if ("--result".equals(args[i])) resultPath = args[i + 1];
        }
        if (requestPath == null || resultPath == null) {
            System.err.println("missing --request or --result");
            System.exit(2);
        }

        String request = Files.readString(Path.of(requestPath), StandardCharsets.UTF_8);
        System.out.println("[JavaJob] request=" + request);

        Map<String, Object> response = new LinkedHashMap<>();
        response.put("success", true);
        response.put("log", "hello from Java");
        Map<String, Object> result = new LinkedHashMap<>();
        result.put("language", "java");
        result.put("message", "hello from Java process mode");
        response.put("result", result);
        response.put("error", null);

        StringBuilder json = new StringBuilder();
        json.append("{\"success\":true,\"log\":\"hello from Java\",");
        json.append("\"result\":{\"language\":\"java\",");
        json.append("\"message\":\"hello from Java process mode\"},\"error\":null}");
        Files.writeString(Path.of(resultPath), json.toString(), StandardCharsets.UTF_8);
    }
}
