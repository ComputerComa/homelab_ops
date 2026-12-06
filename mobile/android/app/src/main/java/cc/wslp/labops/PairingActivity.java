package cc.wslp.labops;

import android.Manifest;
import android.app.Activity;
import android.app.KeyguardManager;
import android.content.pm.PackageManager;
import android.os.Build;
import android.os.Bundle;
import android.text.InputType;
import android.view.View;
import android.widget.Button;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.TextView;
import com.google.firebase.FirebaseApp;
import com.google.firebase.messaging.FirebaseMessaging;
import com.google.mlkit.vision.barcode.common.Barcode;
import com.google.mlkit.vision.codescanner.GmsBarcodeScannerOptions;
import com.google.mlkit.vision.codescanner.GmsBarcodeScanning;
import org.json.JSONException;
import org.json.JSONObject;

public final class PairingActivity extends Activity {
    @Override
    protected void onCreate(Bundle state) {
        super.onCreate(state);
        var layout = new LinearLayout(this);
        layout.setOrientation(LinearLayout.VERTICAL);
        int padding = Math.round(24 * getResources().getDisplayMetrics().density);
        layout.setPadding(padding, padding * 2, padding, padding);
        var title = new TextView(this);
        title.setText("LabOps Approvals");
        title.setTextSize(26);
        layout.addView(title);

        var setup = new LinearLayout(this);
        setup.setOrientation(LinearLayout.VERTICAL);
        layout.addView(setup);

        var server = new EditText(this);
        server.setHint("LabOps HTTPS address");
        server.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_URI);
        server.setText(DeviceSession.preferences(this).getString("server", ""));
        setup.addView(server);

        var code = new EditText(this);
        code.setHint("Pairing code");
        code.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_PASSWORD);
        setup.addView(code);
        var scan = new Button(this);
        scan.setText("Scan pairing QR code");
        setup.addView(scan);
        var pair = new Button(this);
        pair.setText("Pair phone");
        setup.addView(pair);
        var cancel = new Button(this);
        cancel.setText("Cancel re-pairing");
        cancel.setVisibility(View.GONE);
        setup.addView(cancel);

        var paired = new LinearLayout(this);
        paired.setOrientation(LinearLayout.VERTICAL);
        paired.setVisibility(View.GONE);
        var connection = new TextView(this);
        paired.addView(connection);
        var replace = new Button(this);
        replace.setText("Re-pair phone");
        paired.addView(replace);
        layout.addView(paired);

        var status = new TextView(this);
        layout.addView(status);
        setContentView(layout);

        ApprovalNotifications.createChannel(this);
        if (Build.VERSION.SDK_INT >= 33 && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS)
            != PackageManager.PERMISSION_GRANTED) {
            requestPermissions(new String[]{Manifest.permission.POST_NOTIFICATIONS}, 1);
        }

        if (FirebaseApp.getApps(this).isEmpty()) {
            status.setText("This build needs the LabOps Firebase configuration.");
            pair.setEnabled(false);
            scan.setEnabled(false);
            return;
        }

        Runnable showPaired = () -> {
            connection.setText("Paired with " + DeviceSession.preferences(this).getString("server", ""));
            paired.setVisibility(View.VISIBLE);
            setup.setVisibility(View.GONE);
            code.setText("");
            status.setText("Approval requests will appear in your notifications.");
        };
        replace.setOnClickListener(view -> {
            paired.setVisibility(View.GONE);
            setup.setVisibility(View.VISIBLE);
            cancel.setVisibility(View.VISIBLE);
            status.setText("Use a new pairing code from LabOps.");
        });
        cancel.setOnClickListener(view -> showPaired.run());

        try {
            if (DeviceSession.read(this) != null) {
                showPaired.run();
                ApprovalWork.refreshToken(this);
            }
        } catch (Exception error) {
            status.setText("Could not read the saved pairing. Pair again with a fresh code.");
        }
        var scannerOptions = new GmsBarcodeScannerOptions.Builder()
            .setBarcodeFormats(Barcode.FORMAT_QR_CODE)
            .enableAutoZoom()
            .build();
        scan.setOnClickListener(v -> {
            scan.setEnabled(false);
            GmsBarcodeScanning.getClient(this, scannerOptions).startScan().addOnCompleteListener(this, task -> {
                scan.setEnabled(true);
                if (task.isCanceled())
                    return;
                if (!task.isSuccessful()) {
                    status.setText("Could not open the scanner. Try again or enter the pairing code.");
                    return;
                }
                try {
                    String value = task.getResult().getRawValue();
                    if (value == null || value.length() > 2048)
                        throw new IllegalArgumentException();
                    var payload = new JSONObject(value);
                    if (!"labops-pair-v1".equals(payload.getString("type")))
                        throw new IllegalArgumentException();
                    String address = LabOpsApi.origin(payload.getString("server"));
                    String pairingCode = payload.getString("code");
                    if (!pairingCode.matches("[A-Fa-f0-9]{64}"))
                        throw new IllegalArgumentException();
                    server.setText(address);
                    code.setText(pairingCode);
                    status.setText("Check the server address, then tap Pair phone.");
                } catch (JSONException | IllegalArgumentException error) {
                    status.setText("Scan the QR code from the LabOps Approval devices page.");
                }
            });
        });
        pair.setOnClickListener(v -> {
            if (!getSystemService(KeyguardManager.class).isDeviceSecure()) {
                status.setText("Set a screen lock before pairing this phone.");
                return;
            }

            final String origin;
            try {
                origin = LabOpsApi.origin(server.getText().toString());
            } catch (IllegalArgumentException error) {
                status.setText("Enter the HTTPS address of your LabOps server.");
                return;
            }

            String secret = code.getText().toString().trim();
            if (!secret.matches("[a-fA-F0-9]{64}")) {
                status.setText("Enter the pairing code from LabOps.");
                return;
            }

            pair.setEnabled(false);
            scan.setEnabled(false);
            cancel.setEnabled(false);
            status.setText("Pairing…");
            FirebaseMessaging.getInstance().getToken().addOnCompleteListener(task -> {
                if (!task.isSuccessful()) {
                    pair.setEnabled(true);
                    scan.setEnabled(true);
                    cancel.setEnabled(true);
                    status.setText("Could not register for push notifications.");
                    return;
                }

                new Thread(() -> {
                    String message;
                    try {
                        var body = new JSONObject().put("code", secret).put("pushToken", task.getResult());
                        var reply = LabOpsApi.send(origin, "/api/mobile/pair", "POST", null, body);
                        if (reply.status() == 200) {
                            var json = new JSONObject(reply.body());
                            new DeviceSession(origin, json.getString("deviceId"), json.getString("deviceToken"))
                                .save(this);
                            message = null;
                        } else {
                            message = "Pairing failed. Check the server address and generate a fresh code.";
                        }
                    } catch (Exception error) {
                        message = "Could not pair with LabOps.";
                    }
                    String result = message;
                    runOnUiThread(() -> {
                        if (result == null) {
                            showPaired.run();
                        } else {
                            status.setText(result);
                        }
                        cancel.setEnabled(true);
                        code.setText("");
                        pair.setEnabled(true);
                        scan.setEnabled(true);
                    });
                }).start();
            });
        });
    }
}
