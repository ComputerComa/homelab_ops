package cc.wslp.labops;

import android.content.Context;
import androidx.annotation.NonNull;
import androidx.work.Constraints;
import androidx.work.Data;
import androidx.work.ExistingWorkPolicy;
import androidx.work.NetworkType;
import androidx.work.OneTimeWorkRequest;
import androidx.work.WorkManager;
import androidx.work.Worker;
import androidx.work.WorkerParameters;
import com.google.android.gms.tasks.Tasks;
import com.google.firebase.messaging.FirebaseMessaging;
import java.io.IOException;
import java.util.concurrent.TimeUnit;
import org.json.JSONObject;

public final class ApprovalWork extends Worker {
    public ApprovalWork(@NonNull Context context, @NonNull WorkerParameters parameters) {
        super(context, parameters);
    }

    static void decide(Context context, String device, String id, boolean approve) {
        enqueue(context, "decision-" + device + "-" + id, ExistingWorkPolicy.KEEP, new Data.Builder()
            .putString("deviceId", device).putString("requestId", id).putBoolean("approve", approve).build());
    }

    static void refreshToken(Context context) {
        enqueue(context, "push-token", ExistingWorkPolicy.REPLACE, Data.EMPTY);
    }

    private static void enqueue(Context context, String name, ExistingWorkPolicy policy, Data data) {
        var request = new OneTimeWorkRequest.Builder(ApprovalWork.class)
            .setInputData(data)
            .setConstraints(new Constraints.Builder().setRequiredNetworkType(NetworkType.CONNECTED).build())
            .build();
        WorkManager.getInstance(context).enqueueUniqueWork(name, policy, request);
    }

    @NonNull @Override
    public Result doWork() {
        Context context = getApplicationContext();
        String id = getInputData().getString("requestId");
        try {
            var session = DeviceSession.read(context);
            if (session == null) return Result.failure();
            if (id == null) return updateToken(session);
            if (!session.deviceId().equals(getInputData().getString("deviceId"))) return Result.failure();

            var body = new JSONObject().put("approve", getInputData().getBoolean("approve", false));
            var reply = LabOpsApi.send(session.server(), "/api/mobile/approvals/" + id + "/decision",
                "POST", session.secret(), body);
            return switch (reply.status()) {
                case 204 -> finish(context, id, null, Result.success());
                case 409 -> finish(context, id, "This request is no longer pending.", Result.success());
                case 401, 403 -> finish(context, id, "Device access expired or was revoked.", Result.failure());
                case 429, 500, 502, 503, 504 -> retryOrFinish(context, id);
                default -> finish(context, id, "Could not send the decision. Open LabOps to review.", Result.failure());
            };
        } catch (IOException | java.util.concurrent.TimeoutException | java.util.concurrent.ExecutionException error) {
            return retryOrFinish(context, id);
        } catch (Exception error) {
            return finish(context, id, "Could not send the decision. Open LabOps to review.", Result.failure());
        }
    }

    private Result updateToken(DeviceSession session) throws Exception {
        String token = Tasks.await(FirebaseMessaging.getInstance().getToken(), 15, TimeUnit.SECONDS);
        var reply = LabOpsApi.send(session.server(), "/api/mobile/push-token", "PUT", session.secret(),
            new JSONObject().put("pushToken", token));
        if (reply.status() == 204) return Result.success();
        return reply.status() == 429 || reply.status() >= 500
            ? retryOrFinish(getApplicationContext(), null) : Result.failure();
    }

    private Result retryOrFinish(Context context, String id) {
        if (getRunAttemptCount() < 3) return Result.retry();
        return finish(context, id, "Could not reach LabOps. Check the request in LabOps.", Result.failure());
    }

    private Result finish(Context context, String id, String error, Result result) {
        if (id != null) ApprovalNotifications.finish(context, id, error);
        return result;
    }
}
