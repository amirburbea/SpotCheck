package app.spotcheck.auth

/**
 * Decoupled bearer token source. Swap DevAuthTokenProvider -> OIDC PKCE + Android Keystore
 * BiometricPrompt without touching transport or UI code.
 */
interface AuthTokenProvider {
    suspend fun getAccessToken(): String
}

class DevAuthTokenProvider(
    private val devToken: String = "spotcheck-dev-token",
) : AuthTokenProvider {
    override suspend fun getAccessToken(): String = devToken
}
