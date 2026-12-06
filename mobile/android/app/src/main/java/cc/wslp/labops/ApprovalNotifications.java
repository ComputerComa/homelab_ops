package cc.wslp.labops;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.content.Context;
import android.content.Intent;
import android.graphics.drawable.Icon;
import android.net.Uri;

final class ApprovalNotifications {
    private static final String CHANNEL = "approval-requests";

    static void createChannel(Context context) {
        context.getSystemService(NotificationManager.class).createNotificationChannel(
            new NotificationChannel(CHANNEL, "LabOps approvals", NotificationManager.IMPORTANCE_HIGH));
    }

    static void show(Context context, DeviceSession session, String id, String title, String body,
        boolean canApprove, long expiresInMs) {
        createChannel(context);
        var details = new Intent(Intent.ACTION_VIEW, Uri.parse(session.server() + "/approvals/" + id));
        var open = PendingIntent.getActivity(context, 0, details, PendingIntent.FLAG_IMMUTABLE);
        var builder = new Notification.Builder(context, CHANNEL)
            .setSmallIcon(R.drawable.ic_approval)
            .setContentTitle(title)
            .setContentText(body)
            .setStyle(new Notification.BigTextStyle().bigText(body))
            .setContentIntent(open)
            .setVisibility(Notification.VISIBILITY_PRIVATE)
            .setTimeoutAfter(expiresInMs);
        if (canApprove) builder.addAction(action(context, session, id, true));
        builder.addAction(action(context, session, id, false));
        context.getSystemService(NotificationManager.class).notify(id, 1, builder.build());
    }

    static void finish(Context context, String id, String error) {
        var manager = context.getSystemService(NotificationManager.class);
        manager.cancel(id, 1);
        if (error != null) {
            createChannel(context);
            manager.notify(id, 1, new Notification.Builder(context, CHANNEL)
                .setSmallIcon(R.drawable.ic_approval).setContentTitle("LabOps approval")
                .setContentText(error).setAutoCancel(true).build());
        }
    }

    private static Notification.Action action(Context context, DeviceSession session, String id, boolean approve) {
        String verb = approve ? "approve" : "deny";
        var intent = new Intent(context, DecisionReceiver.class)
            .setData(Uri.parse("labops://decision/" + session.deviceId() + "/" + id + "/" + verb))
            .putExtra("requestId", id).putExtra("deviceId", session.deviceId()).putExtra("approve", approve);
        var pending = PendingIntent.getBroadcast(context, 0, intent, PendingIntent.FLAG_IMMUTABLE);
        return new Notification.Action.Builder(Icon.createWithResource(context, R.drawable.ic_approval),
            approve ? "Approve" : "Deny", pending).setAuthenticationRequired(true).build();
    }
}
