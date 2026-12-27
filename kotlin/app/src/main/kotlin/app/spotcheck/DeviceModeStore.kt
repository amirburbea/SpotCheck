package app.spotcheck

import android.content.Context
import app.spotcheck.ui.ThemePreference

enum class AppMode { UNSET, SPOTTER, COMPANION }

interface DeviceModeStore {
    fun getMode(): AppMode
    fun setMode(mode: AppMode)
    fun getBrainWsUrl(): String
    fun setBrainWsUrl(url: String)
    fun getWebBaseUrl(): String
    fun setWebBaseUrl(url: String)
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

    override fun getBrainWsUrl(): String =
        prefs.getString(KEY_BRAIN_URL, DEFAULT_BRAIN_WS_URL) ?: DEFAULT_BRAIN_WS_URL

    override fun setBrainWsUrl(url: String) {
        prefs.edit().putString(KEY_BRAIN_URL, url.trim()).apply()
    }

    override fun getWebBaseUrl(): String =
        prefs.getString(KEY_WEB_URL, DEFAULT_WEB_BASE_URL) ?: DEFAULT_WEB_BASE_URL

    override fun setWebBaseUrl(url: String) {
        prefs.edit().putString(KEY_WEB_URL, url.trim().trimEnd('/')).apply()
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
        private const val KEY_WEB_URL = "web_base_url"
        private const val KEY_THEME = "theme_pref"
        const val DEFAULT_BRAIN_WS_URL = "ws://127.0.0.1:5000/ws"
        const val DEFAULT_WEB_BASE_URL = "http://127.0.0.1:47832"
    }
}
