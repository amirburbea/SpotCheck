package app.spotcheck.auth

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.Base64
import androidx.biometric.BiometricManager
import androidx.biometric.BiometricPrompt
import androidx.core.content.ContextCompat
import androidx.fragment.app.FragmentActivity
import java.security.KeyStore
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

/**
 * Hardware-enforced Android Keystore (AES-256-GCM) + BiometricPrompt vault for storing an OIDC
 * refresh token across cold starts (Android equivalent of Windows DPAPI + Windows Hello).
 *
 * Uses [KeyGenParameterSpec.Builder.setUserAuthenticationRequired] with a short 15-second
 * authentication window (strong biometric or device credential), so the hardware TEE itself
 * enforces a real unlock on both Save and Unlock while keeping PIN/pattern fallback available.
 *
 * Designed to unlock ONCE on app launch into an in-memory AuthSession so mid-workout 50-minute
 * silent access-token refreshes never interrupt the lifter with a biometric popup.
 */
class BiometricTokenVault(private val context: Context) {

    private val prefs = context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)

    fun isBiometricAvailable(): Boolean {
        val mgr = BiometricManager.from(context)
        return mgr.canAuthenticate(ALLOWED_AUTHENTICATORS) == BiometricManager.BIOMETRIC_SUCCESS
    }

    fun hasSavedRefreshToken(): Boolean =
        !prefs.getString(KEY_CIPHERTEXT, null).isNullOrEmpty() &&
            !prefs.getString(KEY_IV, null).isNullOrEmpty()

    fun saveRefreshToken(
        activity: FragmentActivity,
        refreshToken: String,
        onSaved: () -> Unit,
        onError: (String) -> Unit,
    ) {
        authenticate(
            activity = activity,
            title = "Save sign-in",
            subtitle = "Confirm with your fingerprint or screen lock",
            onAuthenticated = {
                runCatching {
                    val cipher = Cipher.getInstance(TRANSFORMATION)
                    cipher.init(Cipher.ENCRYPT_MODE, getOrCreateSecretKey())
                    val encrypted = cipher.doFinal(refreshToken.toByteArray(Charsets.UTF_8))
                    prefs.edit()
                        .putString(KEY_CIPHERTEXT, Base64.encodeToString(encrypted, Base64.NO_WRAP))
                        .putString(KEY_IV, Base64.encodeToString(cipher.iv, Base64.NO_WRAP))
                        .apply()
                }.onSuccess { onSaved() }.onFailure { onError(it.message ?: "Encrypt failed") }
            },
            onError = onError,
        )
    }

    fun unlockRefreshToken(
        activity: FragmentActivity,
        onUnlocked: (String) -> Unit,
        onError: (String) -> Unit,
    ) {
        val ctB64 = prefs.getString(KEY_CIPHERTEXT, null)
        val ivB64 = prefs.getString(KEY_IV, null)
        if (ctB64.isNullOrEmpty() || ivB64.isNullOrEmpty()) {
            onError("No saved refresh token.")
            return
        }

        authenticate(
            activity = activity,
            title = "Unlock SpotCheck",
            subtitle = "Verify your identity to restore your gym session",
            onAuthenticated = {
                runCatching {
                    val iv = Base64.decode(ivB64, Base64.NO_WRAP)
                    val ct = Base64.decode(ctB64, Base64.NO_WRAP)
                    val cipher = Cipher.getInstance(TRANSFORMATION)
                    cipher.init(Cipher.DECRYPT_MODE, getOrCreateSecretKey(), GCMParameterSpec(128, iv))
                    String(cipher.doFinal(ct), Charsets.UTF_8)
                }.onSuccess(onUnlocked).onFailure { onError(it.message ?: "Decrypt failed") }
            },
            onError = onError,
        )
    }

    fun clear() {
        prefs.edit().remove(KEY_CIPHERTEXT).remove(KEY_IV).apply()
        runCatching {
            val ks = KeyStore.getInstance(KEYSTORE_PROVIDER).apply { load(null) }
            if (ks.containsAlias(LEGACY_KEY_ALIAS)) {
                ks.deleteEntry(LEGACY_KEY_ALIAS)
            }
        }
    }

    private fun authenticate(
        activity: FragmentActivity,
        title: String,
        subtitle: String,
        onAuthenticated: () -> Unit,
        onError: (String) -> Unit,
    ) {
        val executor = ContextCompat.getMainExecutor(activity)
        val prompt = BiometricPrompt(
            activity,
            executor,
            object : BiometricPrompt.AuthenticationCallback() {
                override fun onAuthenticationSucceeded(result: BiometricPrompt.AuthenticationResult) {
                    onAuthenticated()
                }

                override fun onAuthenticationError(errorCode: Int, errString: CharSequence) {
                    onError(errString.toString())
                }
            },
        )

        val info = BiometricPrompt.PromptInfo.Builder()
            .setTitle(title)
            .setSubtitle(subtitle)
            .setAllowedAuthenticators(ALLOWED_AUTHENTICATORS)
            .build()

        prompt.authenticate(info)
    }

    private fun getOrCreateSecretKey(): SecretKey {
        val ks = KeyStore.getInstance(KEYSTORE_PROVIDER).apply { load(null) }
        (ks.getKey(KEY_ALIAS, null) as? SecretKey)?.let { return it }

        val keyGen = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, KEYSTORE_PROVIDER)
        val spec = KeyGenParameterSpec.Builder(
            KEY_ALIAS,
            KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT,
        )
            .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
            .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
            .setKeySize(256)
            .setUserAuthenticationRequired(true)
            .setUserAuthenticationParameters(
                AUTH_VALIDITY_SECONDS,
                KeyProperties.AUTH_BIOMETRIC_STRONG or KeyProperties.AUTH_DEVICE_CREDENTIAL,
            )
            .build()
        keyGen.init(spec)
        return keyGen.generateKey()
    }

    companion object {
        private const val KEYSTORE_PROVIDER = "AndroidKeyStore"
        private const val LEGACY_KEY_ALIAS = "spotcheck_oidc_refresh_key"
        private const val KEY_ALIAS = "spotcheck_oidc_refresh_key_v2"
        private const val PREFS_NAME = "spotcheck_token_vault"
        private const val KEY_CIPHERTEXT = "rt_ct"
        private const val KEY_IV = "rt_iv"
        private const val TRANSFORMATION = "AES/GCM/NoPadding"
        private const val AUTH_VALIDITY_SECONDS = 15
        private const val ALLOWED_AUTHENTICATORS =
            BiometricManager.Authenticators.BIOMETRIC_STRONG or
                BiometricManager.Authenticators.DEVICE_CREDENTIAL
    }
}
