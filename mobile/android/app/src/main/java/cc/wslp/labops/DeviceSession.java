package cc.wslp.labops;

import android.content.Context;
import android.content.SharedPreferences;
import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;
import android.util.Base64;
import java.nio.charset.StandardCharsets;
import java.security.KeyStore;
import javax.crypto.Cipher;
import javax.crypto.KeyGenerator;
import javax.crypto.SecretKey;
import javax.crypto.spec.GCMParameterSpec;

record DeviceSession(String server, String deviceId, String secret) {
    private static final String ALIAS = "labops-device-secret";

    static SharedPreferences preferences(Context context) {
        return context.getSharedPreferences("labops", Context.MODE_PRIVATE);
    }

    void save(Context context) throws Exception {
        Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");
        cipher.init(Cipher.ENCRYPT_MODE, key());
        String ciphertext = Base64.encodeToString(
            cipher.doFinal(secret.getBytes(StandardCharsets.UTF_8)), Base64.NO_WRAP);
        boolean saved = preferences(context).edit().putString("server", server).putString("deviceId", deviceId)
            .putString("ciphertext", ciphertext)
            .putString("iv", Base64.encodeToString(cipher.getIV(), Base64.NO_WRAP)).commit();
        if (!saved) throw new java.io.IOException("Could not save the device credential.");
    }

    static DeviceSession read(Context context) throws Exception {
        var prefs = preferences(context);
        String deviceId = prefs.getString("deviceId", null);
        if (deviceId == null) return null;
        Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");
        cipher.init(Cipher.DECRYPT_MODE, key(),
            new GCMParameterSpec(128, Base64.decode(prefs.getString("iv", ""), Base64.DEFAULT)));
        byte[] plaintext = cipher.doFinal(Base64.decode(prefs.getString("ciphertext", ""), Base64.DEFAULT));
        return new DeviceSession(prefs.getString("server", ""), deviceId,
            new String(plaintext, StandardCharsets.UTF_8));
    }

    private static synchronized SecretKey key() throws Exception {
        KeyStore store = KeyStore.getInstance("AndroidKeyStore");
        store.load(null);
        if (store.getKey(ALIAS, null) instanceof SecretKey existing) return existing;
        KeyGenerator generator = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore");
        generator.init(new KeyGenParameterSpec.Builder(ALIAS,
            KeyProperties.PURPOSE_ENCRYPT | KeyProperties.PURPOSE_DECRYPT)
            .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
            .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE).build());
        return generator.generateKey();
    }
}
