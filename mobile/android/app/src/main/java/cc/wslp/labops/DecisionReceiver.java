package cc.wslp.labops;

import android.app.KeyguardManager;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;

public final class DecisionReceiver extends BroadcastReceiver {
    @Override
    public void onReceive(Context context, Intent intent) {
        String id = intent.getStringExtra("requestId");
        String device = intent.getStringExtra("deviceId");
        if (id == null || device == null) return;
        var keyguard = context.getSystemService(KeyguardManager.class);
        if (!keyguard.isDeviceSecure() || keyguard.isDeviceLocked()) {
            ApprovalNotifications.finish(context, id, "Unlock your phone and review this request in LabOps.");
            return;
        }
        ApprovalWork.decide(context, device, id, intent.getBooleanExtra("approve", false));
    }
}
