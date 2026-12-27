package app.spotcheck.auth

/**
 * Decoupled bearer token source backed by OIDC Authorization Code + PKCE and Android Keystore.
 */
interface AuthTokenProvider {
    suspend fun getAccessToken(): String
}
