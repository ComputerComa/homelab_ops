package cc.wslp.labops;

import com.google.firebase.messaging.FirebaseMessagingService;
import com.google.firebase.messaging.RemoteMessage;
import java.time.Instant;
import java.util.UUID;

public final class ApprovalMessagingService extends FirebaseMessagingService {
    @Override
    public void onMessageReceived(RemoteMessage message) {
        try {
            var session = DeviceSession.read(this);
            var data = message.getData();
            if (session == null || !session.deviceId().equals(data.get("deviceId"))) return;
            String id = UUID.fromString(data.get("requestId")).toString();
            long timeout = Instant.parse(data.get("expiresUtc")).toEpochMilli() - System.currentTimeMillis();
            if (timeout > 0) {
                ApprovalNotifications.show(this, session, id, data.get("title"), data.get("body"),
                    "true".equals(data.get("approveInTray")), timeout);
            }
        } catch (Exception ignored) {
            // An expired or malformed push must never create an actionable notification.
        }
    }

    @Override
    public void onNewToken(String token) {
        if (DeviceSession.preferences(this).contains("deviceId")) ApprovalWork.refreshToken(this);
    }
}
