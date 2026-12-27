package app.spotcheck

import android.content.Context

enum class AppMode { UNSET, SPOTTER, COMPANION }

interface DeviceModeStore {
    fun getMode(): AppMode
    fun setMode(mode: AppMode)
    fun getBrainWsUrl(): String
    fun setBrainWsUrl(url: String)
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

    companion object {
        private const val KEY_MODE = "device_mode"
        private const val KEY_BRAIN_URL = "brain_ws_url"
        const val DEFAULT_BRAIN_WS_URL = "ws://127.0.0.1:5000/ws"
    }
}
