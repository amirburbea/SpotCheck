package app.spotcheck.net

import app.spotcheck.auth.OidcConfig
import app.spotcheck.ui.WeightUnit
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import okhttp3.OkHttpClient
import okhttp3.Request
import org.json.JSONArray
import org.json.JSONObject
import java.util.concurrent.TimeUnit

data class BrainAuthDiscovery(
    val baseUrl: String,
    val wsUrl: String,
    val oidcConfig: OidcConfig?,
)

data class HubAccountProfile(
    val oidcIdentity: String,
    val preferredName: String?,
    val role: String,
    val defaultDurationMin: Int?,
    val defaultWeightUnit: WeightUnit,
) {
    val displayName: String
        get() = preferredName?.takeIf { it.isNotBlank() } ?: oidcIdentity

    val isAdminOrOwner: Boolean
        get() = role.equals("owner", ignoreCase = true) || role.equals("admin", ignoreCase = true)
}

data class HubGymSummary(
    val gymId: String,
    val name: String,
    val wifiSsid: String?,
)

sealed interface AccountBootstrapResult {
    data class Enrolled(val profile: HubAccountProfile) : AccountBootstrapResult
    data object AccessDenied : AccountBootstrapResult
    data class Unreachable(val message: String) : AccountBootstrapResult
}

/**
 * Lightweight REST client for SpotCheck.Brain's discovery (/api/auth/config),
 * account (/api/account/me), and gym (/api/gyms) endpoints.
 */
class BrainHubClient(
    private val http: OkHttpClient = OkHttpClient.Builder()
        .connectTimeout(5, TimeUnit.SECONDS)
        .readTimeout(6, TimeUnit.SECONDS)
        .build(),
) {
    suspend fun fetchAuthConfig(rawInput: String): Result<BrainAuthDiscovery> =
        withContext(Dispatchers.IO) {
            runCatching {
                val baseUrl = normalizeBrainBaseUrl(rawInput)
                val wsUrl = deriveBrainWsUrl(baseUrl)
                val req = Request.Builder()
                    .url("$baseUrl/api/auth/config")
                    .get()
                    .build()

                http.newCall(req).execute().use { resp ->
                    if (!resp.isSuccessful) {
                        throw IllegalStateException("Brain responded with HTTP ${resp.code}.")
                    }
                    val body = resp.body?.string().orEmpty()
                    val json = JSONObject(body)
                    val service = json.optString("service")
                    if (service != "SpotCheck.Brain") {
                        throw IllegalStateException("Server at $baseUrl is not a SpotCheck Brain.")
                    }

                    val providers = json.optJSONArray("providers")
                    val oidc = if (providers != null && providers.length() > 0) {
                        val first = providers.getJSONObject(0)
                        val authority = first.optString("authority").trim()
                        val clientId = first.optString("clientId").trim()
                        val scope = first.optString("scope").trim()
                        val redirectUri = first.optString("mobileRedirectUri").trim()
                        if (authority.isNotBlank() && clientId.isNotBlank() && redirectUri.isNotBlank()) {
                            OidcConfig(
                                authority = authority,
                                clientId = clientId,
                                scope = scope.ifBlank { "openid profile offline_access" },
                                redirectUri = redirectUri,
                            )
                        } else {
                            null
                        }
                    } else {
                        null
                    }

                    BrainAuthDiscovery(
                        baseUrl = baseUrl,
                        wsUrl = wsUrl,
                        oidcConfig = oidc,
                    )
                }
            }
        }

    /** Checks that the Brain answers, without connecting; connecting would open a workout. */
    suspend fun isReachable(baseUrl: String): Boolean = withContext(Dispatchers.IO) {
        runCatching {
            val req = Request.Builder().url("${normalizeBrainBaseUrl(baseUrl)}/health").get().build()
            http.newCall(req).execute().use { resp ->
                resp.isSuccessful && JSONObject(resp.body?.string().orEmpty()).optString("service") == "SpotCheck.Brain"
            }
        }.getOrDefault(false)
    }

    suspend fun fetchAccountMe(baseUrl: String, bearerToken: String): AccountBootstrapResult =
        withContext(Dispatchers.IO) {
            try {
                val cleanBase = normalizeBrainBaseUrl(baseUrl)
                val req = Request.Builder()
                    .url("$cleanBase/api/account/me")
                    .header("Authorization", "Bearer $bearerToken")
                    .get()
                    .build()

                http.newCall(req).execute().use { resp ->
                    when (resp.code) {
                        403 -> AccountBootstrapResult.AccessDenied
                        in 200..299 -> {
                            val json = JSONObject(resp.body?.string().orEmpty())
                            val prefs = json.optJSONObject("preferences")
                            val unitRaw = prefs?.optString("defaultWeightUnit").orEmpty()
                            val unit = if (unitRaw.equals("kg", ignoreCase = true)) {
                                WeightUnit.KG
                            } else {
                                WeightUnit.LB
                            }
                            val duration = when {
                                prefs == null || !prefs.has("defaultDurationMin") -> 60
                                prefs.isNull("defaultDurationMin") -> null
                                else -> prefs.optInt("defaultDurationMin")
                            }
                            AccountBootstrapResult.Enrolled(
                                HubAccountProfile(
                                    oidcIdentity = json.optString("oidcIdentity", "Athlete"),
                                    preferredName = json.optString("preferredName").takeIf { it.isNotBlank() && it != "null" },
                                    role = json.optString("role", "user"),
                                    defaultDurationMin = duration,
                                    defaultWeightUnit = unit,
                                ),
                            )
                        }
                        else -> AccountBootstrapResult.Unreachable("Brain returned HTTP ${resp.code}.")
                    }
                }
            } catch (t: Throwable) {
                AccountBootstrapResult.Unreachable(t.message ?: "Could not reach SpotCheck Brain.")
            }
        }

    suspend fun fetchGyms(baseUrl: String, bearerToken: String): List<HubGymSummary> =
        withContext(Dispatchers.IO) {
            runCatching {
                val cleanBase = normalizeBrainBaseUrl(baseUrl)
                val req = Request.Builder()
                    .url("$cleanBase/api/gyms")
                    .header("Authorization", "Bearer $bearerToken")
                    .get()
                    .build()

                http.newCall(req).execute().use { resp ->
                    if (!resp.isSuccessful) return@runCatching emptyList()
                    val arr = JSONArray(resp.body?.string().orEmpty())
                    val result = ArrayList<HubGymSummary>(arr.length())
                    for (i in 0 until arr.length()) {
                        val obj = arr.getJSONObject(i)
                        val name = obj.optString("name").trim()
                        if (name.isNotBlank()) {
                            result.add(
                                HubGymSummary(
                                    gymId = obj.optString("gymId"),
                                    name = name,
                                    wifiSsid = obj.optString("wifiSsid").takeIf { it.isNotBlank() && it != "null" },
                                ),
                            )
                        }
                    }
                    result.sortedBy { it.name.lowercase() }
                }
            }.getOrDefault(emptyList())
        }

    companion object {
        fun normalizeBrainBaseUrl(raw: String): String {
            val trimmed = raw.trim()
            if (trimmed.isBlank()) {
                return "http://127.0.0.1:5000"
            }
            val withScheme = when {
                trimmed.startsWith("ws://", ignoreCase = true) -> "http://${trimmed.substring(5)}"
                trimmed.startsWith("wss://", ignoreCase = true) -> "https://${trimmed.substring(6)}"
                trimmed.startsWith("http://", ignoreCase = true) ||
                    trimmed.startsWith("https://", ignoreCase = true) -> trimmed
                else -> "http://$trimmed"
            }
            return withScheme
                .removeSuffix("/ws")
                .trimEnd('/')
        }

        private val LOCAL_HOST = Regex(
            """(10|192\.168|169\.254|172\.(1[6-9]|2\d|3[01])|100\.(6[4-9]|[7-9]\d|1[01]\d|12[0-7]))\..*|.*\.(local|lan|home\.arpa)|[^.]+""",
            RegexOption.IGNORE_CASE,
        )

        /** Whether Android 17 treats this address as the local network, which needs a permission. */
        fun isLocalNetworkUrl(rawUrl: String): Boolean {
            val host = normalizeBrainBaseUrl(rawUrl).substringAfter("://").substringBefore('/').substringBefore(':')
            return !host.equals("localhost", ignoreCase = true) && LOCAL_HOST.matches(host)
        }

        fun deriveBrainWsUrl(baseUrl: String): String {
            val clean = normalizeBrainBaseUrl(baseUrl)
            val wsBase = when {
                clean.startsWith("https://", ignoreCase = true) -> "wss://${clean.substring(8)}"
                clean.startsWith("http://", ignoreCase = true) -> "ws://${clean.substring(7)}"
                else -> "ws://$clean"
            }
            return "$wsBase/ws"
        }
    }
}
