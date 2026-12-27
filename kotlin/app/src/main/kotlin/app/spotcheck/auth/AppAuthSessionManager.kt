package app.spotcheck.auth

import android.content.Context
import android.content.Intent
import android.net.Uri
import android.util.Base64
import androidx.fragment.app.FragmentActivity
import app.spotcheck.BuildConfig
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import net.openid.appauth.AuthorizationException
import net.openid.appauth.AuthorizationRequest
import net.openid.appauth.AuthorizationResponse
import net.openid.appauth.AuthorizationService
import net.openid.appauth.AuthorizationServiceConfiguration
import net.openid.appauth.GrantTypeValues
import net.openid.appauth.ResponseTypeValues
import net.openid.appauth.TokenRequest
import net.openid.appauth.TokenResponse
import org.json.JSONObject
import kotlin.coroutines.resume
import kotlin.coroutines.resumeWithException

data class OidcConfig(
    val authority: String = BuildConfig.OIDC_AUTHORITY,
    val clientId: String = BuildConfig.OIDC_CLIENT_ID,
    val scope: String = BuildConfig.OIDC_SCOPE,
    val redirectUri: String = BuildConfig.OIDC_REDIRECT_URI,
) {
    val isConfigured: Boolean
        get() = authority.isNotBlank() && clientId.isNotBlank() && redirectUri.isNotBlank()

    val discoveryUri: Uri
        get() = Uri.parse("${authority.trimEnd('/')}/.well-known/openid-configuration")
}

enum class AuthKind {
    OIDC,
    DEV_TOKEN,
}

sealed interface AuthState {
    data object SignedOut : AuthState
    data object LockedVault : AuthState
    data class Busy(val message: String) : AuthState
    data class SignedIn(
        val displayName: String,
        val kind: AuthKind,
        val hasSavedBiometric: Boolean,
    ) : AuthState
    data class Error(val message: String, val canUnlockVault: Boolean) : AuthState
}

/**
 * Decoupled OIDC Authorization Code + PKCE session manager backed by AppAuth and
 * [BiometricTokenVault]. Unlocks the refresh token once on cold start into memory, then performs
 * silent background access-token refreshes during workouts with zero biometric interruptions.
 */
class AppAuthSessionManager(
    context: Context,
    val config: OidcConfig = OidcConfig(),
    private val vault: BiometricTokenVault = BiometricTokenVault(context),
    private val devToken: String = "spotcheck-dev-token",
) : AuthTokenProvider {

    private val authService = AuthorizationService(context)
    private val tokenMutex = Mutex()

    private var serviceConfig: AuthorizationServiceConfiguration? = null
    private var accessToken: String? = null
    private var accessTokenExpiresAtMs: Long = 0L
    private var refreshToken: String? = null
    private var displayName: String = "Athlete"
    private var authKind: AuthKind? = null
    private var promptLoginOnNextAuth: Boolean = false

    private val _state = MutableStateFlow<AuthState>(
        if (vault.hasSavedRefreshToken() && config.isConfigured) AuthState.LockedVault else AuthState.SignedOut,
    )
    val state: StateFlow<AuthState> = _state.asStateFlow()

    private val _offerBiometricSave = MutableStateFlow(false)
    val offerBiometricSave: StateFlow<Boolean> = _offerBiometricSave.asStateFlow()

    val isBiometricAvailable: Boolean
        get() = vault.isBiometricAvailable()

    val hasSavedVaultToken: Boolean
        get() = vault.hasSavedRefreshToken()

    fun signInWithDevToken() {
        authKind = AuthKind.DEV_TOKEN
        accessToken = devToken
        accessTokenExpiresAtMs = Long.MAX_VALUE
        refreshToken = null
        displayName = "Dev Token (local)"
        _offerBiometricSave.value = false
        _state.value = AuthState.SignedIn(
            displayName = displayName,
            kind = AuthKind.DEV_TOKEN,
            hasSavedBiometric = vault.hasSavedRefreshToken(),
        )
    }

    suspend fun createAuthorizationIntent(): Intent {
        if (!config.isConfigured) {
            throw IllegalStateException("OIDC is not configured in local.properties.")
        }
        _state.value = AuthState.Busy("Contacting identity provider...")
        val svcConfig = ensureDiscoveryConfig()
        val requestBuilder = AuthorizationRequest.Builder(
            svcConfig,
            config.clientId,
            ResponseTypeValues.CODE,
            Uri.parse(config.redirectUri),
        ).setScope(config.scope)
        if (promptLoginOnNextAuth) {
            requestBuilder.setPrompt(AuthorizationRequest.Prompt.LOGIN)
        }
        return authService.getAuthorizationRequestIntent(requestBuilder.build())
    }

    suspend fun handleAuthorizationResult(data: Intent?) {
        if (data == null) {
            _state.value = if (vault.hasSavedRefreshToken()) AuthState.LockedVault else AuthState.SignedOut
            return
        }

        val resp = AuthorizationResponse.fromIntent(data)
        val ex = AuthorizationException.fromIntent(data)
        if (resp == null) {
            val msg = ex?.errorDescription ?: ex?.message ?: "Sign-in cancelled."
            _state.value = AuthState.Error(msg, canUnlockVault = vault.hasSavedRefreshToken())
            return
        }

        _state.value = AuthState.Busy("Exchanging authorization code...")
        try {
            val tokenResp = performTokenRequest(resp.createTokenExchangeRequest())
            applyTokenResponse(tokenResp, fromVaultUnlock = false)
        } catch (t: Throwable) {
            _state.value = AuthState.Error(
                message = t.message ?: "Token exchange failed.",
                canUnlockVault = vault.hasSavedRefreshToken(),
            )
        }
    }

    fun unlockWithBiometrics(
        activity: FragmentActivity,
        launchRefresh: (suspend () -> Unit) -> Unit,
    ) {
        if (!vault.hasSavedRefreshToken()) {
            _state.value = AuthState.SignedOut
            return
        }

        vault.unlockRefreshToken(
            activity = activity,
            onUnlocked = { savedRefresh ->
                launchRefresh {
                    _state.value = AuthState.Busy("Restoring session...")
                    try {
                        val svcConfig = ensureDiscoveryConfig()
                        val req = TokenRequest.Builder(svcConfig, config.clientId)
                            .setGrantType(GrantTypeValues.REFRESH_TOKEN)
                            .setRefreshToken(savedRefresh)
                            .setScope(config.scope)
                            .build()
                        val tokenResp = performTokenRequest(req)
                        refreshToken = tokenResp.refreshToken ?: savedRefresh
                        applyTokenResponse(tokenResp, fromVaultUnlock = true)
                    } catch (t: Throwable) {
                        _state.value = AuthState.Error(
                            message = "Saved session expired (${t.message ?: "refresh failed"}). Please sign in again.",
                            canUnlockVault = false,
                        )
                        vault.clear()
                    }
                }
            },
            onError = { err ->
                _state.value = AuthState.Error(err, canUnlockVault = vault.hasSavedRefreshToken())
            },
        )
    }

    fun saveRefreshTokenToVault(
        activity: FragmentActivity,
        onError: (String) -> Unit = {},
    ) {
        val rt = refreshToken
        if (rt.isNullOrBlank()) {
            _offerBiometricSave.value = false
            return
        }

        vault.saveRefreshToken(
            activity = activity,
            refreshToken = rt,
            onSaved = {
                _offerBiometricSave.value = false
                val current = _state.value
                if (current is AuthState.SignedIn) {
                    _state.value = current.copy(hasSavedBiometric = vault.hasSavedRefreshToken())
                }
            },
            onError = { err ->
                _offerBiometricSave.value = false
                onError(err)
            },
        )
    }

    fun dismissBiometricSaveOffer() {
        _offerBiometricSave.value = false
    }

    fun signOut() {
        accessToken = null
        accessTokenExpiresAtMs = 0L
        refreshToken = null
        authKind = null
        promptLoginOnNextAuth = true
        _offerBiometricSave.value = false
        vault.clear()
        _state.value = AuthState.SignedOut
    }

    override suspend fun getAccessToken(): String = tokenMutex.withLock {
        if (authKind == AuthKind.DEV_TOKEN) {
            return devToken
        }

        val current = accessToken
        val nowMs = System.currentTimeMillis()
        if (!current.isNullOrBlank() && nowMs + REFRESH_SKEW_MS < accessTokenExpiresAtMs) {
            return current
        }

        val rt = refreshToken
        if (!rt.isNullOrBlank() && config.isConfigured) {
            val svcConfig = ensureDiscoveryConfig()
            val req = TokenRequest.Builder(svcConfig, config.clientId)
                .setGrantType(GrantTypeValues.REFRESH_TOKEN)
                .setRefreshToken(rt)
                .setScope(config.scope)
                .build()
            val tokenResp = performTokenRequest(req)
            applyTokenResponse(tokenResp, fromVaultUnlock = true)
            val refreshed = accessToken
            if (!refreshed.isNullOrBlank()) {
                return refreshed
            }
        }

        // Fallback so dev mode never hard-crashes if called before sign-in
        return current ?: devToken
    }

    fun dispose() {
        authService.dispose()
    }

    private fun applyTokenResponse(tokenResp: TokenResponse, fromVaultUnlock: Boolean) {
        val token = tokenResp.accessToken
            ?: throw IllegalStateException("Identity provider did not return an access token.")
        accessToken = token
        accessTokenExpiresAtMs = tokenResp.accessTokenExpirationTime
            ?: (System.currentTimeMillis() + 50L * 60L * 1000L)
        if (!tokenResp.refreshToken.isNullOrBlank()) {
            refreshToken = tokenResp.refreshToken
            if (fromVaultUnlock) {
                vault.updateRefreshTokenSilently(tokenResp.refreshToken!!)
            }
        }
        promptLoginOnNextAuth = false
        authKind = AuthKind.OIDC
        displayName = extractDisplayName(tokenResp.idToken) ?: extractDisplayName(token) ?: "Signed-in Athlete"

        val canOfferSave = !fromVaultUnlock &&
            !refreshToken.isNullOrBlank() &&
            vault.isBiometricAvailable()
        _offerBiometricSave.value = canOfferSave

        _state.value = AuthState.SignedIn(
            displayName = displayName,
            kind = AuthKind.OIDC,
            hasSavedBiometric = vault.hasSavedRefreshToken(),
        )
    }

    private suspend fun ensureDiscoveryConfig(): AuthorizationServiceConfiguration {
        serviceConfig?.let { return it }
        val fetched = suspendCancellableCoroutine<AuthorizationServiceConfiguration> { cont ->
            AuthorizationServiceConfiguration.fetchFromUrl(config.discoveryUri) { cfg, ex ->
                if (cfg != null) {
                    cont.resume(cfg)
                } else {
                    cont.resumeWithException(
                        ex ?: IllegalStateException("Failed to fetch OIDC discovery document."),
                    )
                }
            }
        }
        serviceConfig = fetched
        return fetched
    }

    private suspend fun performTokenRequest(request: TokenRequest): TokenResponse =
        suspendCancellableCoroutine { cont ->
            authService.performTokenRequest(request) { resp, ex ->
                if (resp != null) {
                    cont.resume(resp)
                } else {
                    cont.resumeWithException(
                        ex ?: IllegalStateException("Token request failed."),
                    )
                }
            }
        }

    private fun extractDisplayName(jwt: String?): String? {
        if (jwt.isNullOrBlank()) return null
        val parts = jwt.split('.')
        if (parts.size < 2) return null
        return runCatching {
            val payloadBytes = Base64.decode(parts[1], Base64.URL_SAFE or Base64.NO_WRAP or Base64.NO_PADDING)
            val json = JSONObject(String(payloadBytes, Charsets.UTF_8))
            listOf("name", "preferred_username", "email", "sub")
                .firstNotNullOfOrNull { key -> json.optString(key).takeIf { it.isNotBlank() } }
        }.getOrNull()
    }

    companion object {
        private const val REFRESH_SKEW_MS = 2L * 60L * 1000L
    }
}
