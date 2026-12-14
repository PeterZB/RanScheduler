import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.LinkedHashMap;
import java.util.Map;

/**
 * RanScheduler Java 任务示例。
 *
 * 编译：
 *   javac --release 17 SampleJob.java
 *   jar --create --file sample-job.jar --main-class SampleJob SampleJob.class
 *
 * 添加任务：
 *   rs task add --name java-hello --cron "0/30 * * * * ?" --type java \
 *     --jar D:/code/Product/RanScheduler/examples/java/sample-job.jar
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

        Map<String, Object> result = new LinkedHashMap<>();
        result.put("language", "java");
        result.put("message", "hello from Java process mode");

        Map<String, Object> response = new LinkedHashMap<>();
        response.put("success", true);
        response.put("log", "hello from Java");
        response.put("result", result);
        response.put("error", null);

        StringBuilder json = new StringBuilder();
        json.append("{\"success\":true,\"log\":\"hello from Java\",");
        json.append("\"result\":{\"language\":\"java\",");
        json.append("\"message\":\"hello from Java process mode\"},\"error\":null}");
        Files.writeString(Path.of(resultPath), json.toString(), StandardCharsets.UTF_8);
    }
}
