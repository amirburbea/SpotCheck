package app.spotcheck.auth

import android.content.Context
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyProperties
import android.util.Base64
import androidx.biometric.BiometricManager
import androidx.biometric.BiometricPrompt
import androidx.core.content.ContextCompat
import androidx.fragment.app.FragmentActivity
import java.security.KeyPair
import java.security.KeyPairGenerator
import java.security.KeyStore
import java.security.PrivateKey
import java.security.PublicKey
import java.security.spec.MGF1ParameterSpec
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.OAEPParameterSpec
import javax.crypto.spec.PSource
import javax.crypto.spec.SecretKeySpec

/**
 * Hardware-enforced Android Keystore + BiometricPrompt vault using RSA-2048 OAEP + AES-256-GCM
 * envelope encryption:
 *
 * - **Save (first time):** Prompts [BiometricPrompt] for explicit user confirmation, then seals
 *   the refresh token with an ephemeral AES-256-GCM key wrapped by the Keystore RSA public key.
 * - **Silent rotation update:** Because encrypting with the RSA public key reveals no secrets,
 *   OCI single-use rotated refresh tokens can be re-sealed immediately after cold-start unlock
 *   and during 50-minute mid-workout background refreshes with zero extra biometric popups.
 * - **Unlock (cold start):** Hardware TEE enforces [setUserAuthenticationRequired] before the
 *   RSA private key can unwrap the AES key and decrypt the refresh token.
 */
class BiometricTokenVault(private val context: Context) {

    private val prefs = context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)

    fun isBiometricAvailable(): Boolean {
        val mgr = BiometricManager.from(context)
        return mgr.canAuthenticate(ALLOWED_AUTHENTICATORS) == BiometricManager.BIOMETRIC_SUCCESS
    }

    fun hasSavedRefreshToken(): Boolean =
        !prefs.getString(KEY_WRAPPED_DEK, null).isNullOrEmpty() &&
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
                runCatching { sealRefreshToken(refreshToken) }
                    .onSuccess { onSaved() }
                    .onFailure { onError(it.message ?: "Encrypt failed") }
            },
            onError = onError,
        )
    }

    /**
     * Re-seals a newly rotated OIDC refresh token using the Keystore RSA public key.
     * Only writes if the user already opted into biometric persistence.
     */
    fun updateRefreshTokenSilently(refreshToken: String) {
        if (!hasSavedRefreshToken()) return
        runCatching { sealRefreshToken(refreshToken) }
    }

    fun unlockRefreshToken(
        activity: FragmentActivity,
        onUnlocked: (String) -> Unit,
        onError: (String) -> Unit,
    ) {
        val wrappedDekB64 = prefs.getString(KEY_WRAPPED_DEK, null)
        val ctB64 = prefs.getString(KEY_CIPHERTEXT, null)
        val ivB64 = prefs.getString(KEY_IV, null)
        if (wrappedDekB64.isNullOrEmpty() || ctB64.isNullOrEmpty() || ivB64.isNullOrEmpty()) {
            onError("No saved refresh token.")
            return
        }

        authenticate(
            activity = activity,
            title = "Unlock SpotCheck",
            subtitle = "Verify your identity to restore your gym session",
            onAuthenticated = {
                runCatching {
                    val rsaCipher = Cipher.getInstance(RSA_TRANSFORMATION)
                    rsaCipher.init(Cipher.DECRYPT_MODE, getPrivateKey(), OAEP_PARAMS)
                    val rawAesKey = rsaCipher.doFinal(Base64.decode(wrappedDekB64, Base64.NO_WRAP))

                    val aesCipher = Cipher.getInstance(AES_TRANSFORMATION)
                    aesCipher.init(
                        Cipher.DECRYPT_MODE,
                        SecretKeySpec(rawAesKey, "AES"),
                        GCMParameterSpec(128, Base64.decode(ivB64, Base64.NO_WRAP)),
                    )
                    String(aesCipher.doFinal(Base64.decode(ctB64, Base64.NO_WRAP)), Charsets.UTF_8)
                }.onSuccess(onUnlocked).onFailure { onError(it.message ?: "Decrypt failed") }
            },
            onError = onError,
        )
    }

    fun clear() {
        prefs.edit()
            .remove(KEY_WRAPPED_DEK)
            .remove(KEY_CIPHERTEXT)
            .remove(KEY_IV)
            .apply()
        runCatching {
            val ks = KeyStore.getInstance(KEYSTORE_PROVIDER).apply { load(null) }
            for (legacy in LEGACY_KEY_ALIASES) {
                if (ks.containsAlias(legacy)) ks.deleteEntry(legacy)
            }
        }
    }

    private fun sealRefreshToken(refreshToken: String) {
        val publicKey = getOrCreateKeyPair().public

        // Ephemeral 256-bit AES data-encryption key (DEK)
        val dekGen = KeyGenerator.getInstance("AES").apply { init(256) }
        val dek = dekGen.generateKey()

        val aesCipher = Cipher.getInstance(AES_TRANSFORMATION)
        aesCipher.init(Cipher.ENCRYPT_MODE, dek)
        val encryptedToken = aesCipher.doFinal(refreshToken.toByteArray(Charsets.UTF_8))

        val rsaCipher = Cipher.getInstance(RSA_TRANSFORMATION)
        rsaCipher.init(Cipher.ENCRYPT_MODE, publicKey, OAEP_PARAMS)
        val wrappedDek = rsaCipher.doFinal(dek.encoded)

        prefs.edit()
            .putString(KEY_WRAPPED_DEK, Base64.encodeToString(wrappedDek, Base64.NO_WRAP))
            .putString(KEY_CIPHERTEXT, Base64.encodeToString(encryptedToken, Base64.NO_WRAP))
            .putString(KEY_IV, Base64.encodeToString(aesCipher.iv, Base64.NO_WRAP))
            .apply()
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

    private fun getOrCreateKeyPair(): KeyPair {
        val ks = KeyStore.getInstance(KEYSTORE_PROVIDER).apply { load(null) }
        val existingPrivate = ks.getKey(KEY_ALIAS, null) as? PrivateKey
        val existingPublic = ks.getCertificate(KEY_ALIAS)?.publicKey
        if (existingPrivate != null && existingPublic != null) {
            return KeyPair(existingPublic, existingPrivate)
        }

        val kpg = KeyPairGenerator.getInstance(KeyProperties.KEY_ALGORITHM_RSA, KEYSTORE_PROVIDER)
        val spec = KeyGenParameterSpec.Builder(
            KEY_ALIAS,
            KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT,
        )
            .setKeySize(2048)
            .setDigests(KeyProperties.DIGEST_SHA256, KeyProperties.DIGEST_SHA1)
            .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_RSA_OAEP)
            .setUserAuthenticationRequired(true)
            .setUserAuthenticationParameters(
                AUTH_VALIDITY_SECONDS,
                KeyProperties.AUTH_BIOMETRIC_STRONG or KeyProperties.AUTH_DEVICE_CREDENTIAL,
            )
            .build()
        kpg.initialize(spec)
        return kpg.generateKeyPair()
    }

    private fun getPrivateKey(): PrivateKey = getOrCreateKeyPair().private

    companion object {
        private const val KEYSTORE_PROVIDER = "AndroidKeyStore"
        private val LEGACY_KEY_ALIASES = listOf(
            "spotcheck_oidc_refresh_key",
            "spotcheck_oidc_refresh_key_v2",
        )
        private const val KEY_ALIAS = "spotcheck_oidc_rsa_v3"
        private const val PREFS_NAME = "spotcheck_token_vault"
        private const val KEY_WRAPPED_DEK = "rt_dek"
        private const val KEY_CIPHERTEXT = "rt_ct"
        private const val KEY_IV = "rt_iv"
        private const val AES_TRANSFORMATION = "AES/GCM/NoPadding"
        private const val RSA_TRANSFORMATION = "RSA/ECB/OAEPWithSHA-256AndMGF1Padding"
        private val OAEP_PARAMS = OAEPParameterSpec(
            "SHA-256",
            "MGF1",
            MGF1ParameterSpec.SHA1,
            PSource.PSpecified.DEFAULT,
        )
        private const val AUTH_VALIDITY_SECONDS = 15
        private const val ALLOWED_AUTHENTICATORS =
            BiometricManager.Authenticators.BIOMETRIC_STRONG or
                BiometricManager.Authenticators.DEVICE_CREDENTIAL
    }
}
