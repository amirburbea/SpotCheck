package app.spotcheck

import android.content.Context
import app.spotcheck.auth.OidcConfig
import app.spotcheck.net.BrainHubClient
import app.spotcheck.ui.ThemePreference

enum class AppMode { UNSET, SPOTTER, COMPANION }

interface DeviceModeStore {
    fun getMode(): AppMode
    fun setMode(mode: AppMode)
    fun hasConfiguredBrainUrl(): Boolean
    fun getBrainBaseUrl(): String
    fun getBrainWsUrl(): String
    fun setBrainUrl(url: String)
    fun getCachedOidcConfig(): OidcConfig?
    fun setCachedOidcConfig(config: OidcConfig?)
    fun getThemePreference(): ThemePreference
    fun setThemePreference(pref: ThemePreference)
}

class SharedPrefsDeviceModeStore(context: Context) : DeviceModeStore {
    private val prefs = context.getSharedPreferences("spotcheck_prefs", Context.MODE_PRIVATE)

    override fun getMode(): AppMode {
        val raw = prefs.getString(KEY_MODE, null) ?: return AppMode.UNSET
        return runCatching { AppMode.valueOf(raw) }.getOrDefault(AppMode.UNSET)
    }

    override fun setMode(mode: AppMode) {
        prefs.edit().putString(KEY_MODE, mode.name).apply()
    }

    override fun hasConfiguredBrainUrl(): Boolean =
        !prefs.getString(KEY_BRAIN_URL, null).isNullOrBlank()

    override fun getBrainBaseUrl(): String {
        val raw = prefs.getString(KEY_BRAIN_URL, DEFAULT_BRAIN_BASE_URL) ?: DEFAULT_BRAIN_BASE_URL
        return BrainHubClient.normalizeBrainBaseUrl(raw)
    }

    override fun getBrainWsUrl(): String =
        BrainHubClient.deriveBrainWsUrl(getBrainBaseUrl())

    override fun setBrainUrl(url: String) {
        val normalized = BrainHubClient.normalizeBrainBaseUrl(url)
        prefs.edit().putString(KEY_BRAIN_URL, normalized).apply()
    }

    override fun getCachedOidcConfig(): OidcConfig? {
        val authority = prefs.getString(KEY_OIDC_AUTHORITY, null).orEmpty()
        val clientId = prefs.getString(KEY_OIDC_CLIENT_ID, null).orEmpty()
        val redirectUri = prefs.getString(KEY_OIDC_REDIRECT_URI, null).orEmpty()
        val scope = prefs.getString(KEY_OIDC_SCOPE, null).orEmpty()
        if (authority.isBlank() || clientId.isBlank() || redirectUri.isBlank()) {
            return null
        }
        return OidcConfig(
            authority = authority,
            clientId = clientId,
            scope = scope.ifBlank { "openid profile offline_access" },
            redirectUri = redirectUri,
        )
    }

    override fun setCachedOidcConfig(config: OidcConfig?) {
        val ed = prefs.edit()
        if (config == null) {
            ed.remove(KEY_OIDC_AUTHORITY)
                .remove(KEY_OIDC_CLIENT_ID)
                .remove(KEY_OIDC_SCOPE)
                .remove(KEY_OIDC_REDIRECT_URI)
        } else {
            ed.putString(KEY_OIDC_AUTHORITY, config.authority)
                .putString(KEY_OIDC_CLIENT_ID, config.clientId)
                .putString(KEY_OIDC_SCOPE, config.scope)
                .putString(KEY_OIDC_REDIRECT_URI, config.redirectUri)
        }
        ed.apply()
    }

    override fun getThemePreference(): ThemePreference {
        val raw = prefs.getString(KEY_THEME, null) ?: return ThemePreference.SYSTEM
        return runCatching { ThemePreference.valueOf(raw) }.getOrDefault(ThemePreference.SYSTEM)
    }

    override fun setThemePreference(pref: ThemePreference) {
        prefs.edit().putString(KEY_THEME, pref.name).apply()
    }

    companion object {
        private const val KEY_MODE = "device_mode"
        private const val KEY_BRAIN_URL = "brain_ws_url"
        private const val KEY_THEME = "theme_pref"
        private const val KEY_OIDC_AUTHORITY = "oidc_authority"
        private const val KEY_OIDC_CLIENT_ID = "oidc_client_id"
        private const val KEY_OIDC_SCOPE = "oidc_scope"
        private const val KEY_OIDC_REDIRECT_URI = "oidc_redirect_uri"
        const val DEFAULT_BRAIN_BASE_URL = "http://127.0.0.1:5000"
        const val DEFAULT_BRAIN_WS_URL = "ws://127.0.0.1:5000/ws"
    }
}
