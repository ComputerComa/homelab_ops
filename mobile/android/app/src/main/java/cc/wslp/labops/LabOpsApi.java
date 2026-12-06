package cc.wslp.labops;

import java.io.IOException;
import java.net.URI;
import java.nio.charset.StandardCharsets;
import javax.net.ssl.HttpsURLConnection;
import org.json.JSONObject;

final class LabOpsApi {
    record Reply(int status, String body) {}

    static String origin(String input) {
        URI uri = URI.create(input.trim());
        if (!"https".equalsIgnoreCase(uri.getScheme()) || uri.getHost() == null ||
            uri.getUserInfo() != null || uri.getQuery() != null || uri.getFragment() != null ||
            (!uri.getPath().isEmpty() && !uri.getPath().equals("/"))) {
            throw new IllegalArgumentException("Enter the HTTPS address of your LabOps server.");
        }
        return "https://" + uri.getRawAuthority();
    }

    static Reply send(String server, String path, String method, String secret, JSONObject body)
        throws IOException {
        var connection = (HttpsURLConnection) URI.create(server + path).toURL().openConnection();
        try {
            connection.setInstanceFollowRedirects(false);
            connection.setConnectTimeout(8000);
            connection.setReadTimeout(8000);
            connection.setRequestMethod(method);
            connection.setRequestProperty("Content-Type", "application/json");
            if (secret != null) connection.setRequestProperty("Authorization", "Bearer " + secret);
            connection.setDoOutput(true);
            try (var output = connection.getOutputStream()) {
                output.write(body.toString().getBytes(StandardCharsets.UTF_8));
            }
            int status = connection.getResponseCode();
            if (status != 200) return new Reply(status, "");
            try (var stream = connection.getInputStream()) {
                return new Reply(status, new String(stream.readNBytes(8192), StandardCharsets.UTF_8));
            }
        } finally {
            connection.disconnect();
        }
    }
}
