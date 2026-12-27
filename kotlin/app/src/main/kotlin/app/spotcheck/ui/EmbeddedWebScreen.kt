package app.spotcheck.ui

import android.annotation.SuppressLint
import android.net.Uri
import android.view.ViewGroup
import android.webkit.WebResourceRequest
import android.webkit.WebView
import android.webkit.WebViewClient
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.statusBarsPadding
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.swiperefreshlayout.widget.SwipeRefreshLayout
import androidx.webkit.WebViewCompat
import androidx.webkit.WebViewFeature
import kotlinx.coroutines.launch
import org.json.JSONObject

data class EmbeddedWebRoute(
    val title: String,
    val path: String,
)

/**
 * Full-screen embedded WebView hosting SpotCheck's Angular 22 pages (Gym Builder, Profile & Goals,
 * Hub Admin) with an origin-locked `WebViewCompat.addWebMessageListener` ("spotcheckHost") channel
 * that hands the native OIDC Bearer token directly to Angular's conditional `NativeBridgeService`.
 */
@SuppressLint("SetJavaScriptEnabled")
@Composable
fun EmbeddedWebScreen(
    title: String,
    baseUrl: String,
    path: String,
    oidcIdentity: String,
    themePreference: ThemePreference,
    getAccessToken: suspend () -> String,
    onClose: () -> Unit,
) {
    val c = SpotCheckPalette.colors
    val scope = rememberCoroutineScope()
    var webViewRef by remember { mutableStateOf<WebView?>(null) }
    val fullUrl = "${baseUrl.trimEnd('/')}/${path.trimStart('/')}"
    val parsedBase = Uri.parse(baseUrl)
    val trustedOrigin = buildString {
        append(parsedBase.scheme ?: "http")
        append("://")
        append(parsedBase.host ?: "127.0.0.1")
        if (parsedBase.port != -1) {
            append(":${parsedBase.port}")
        }
    }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .background(c.background)
            .statusBarsPadding()
            .navigationBarsPadding(),
    ) {
        Row(
            modifier = Modifier
                .fillMaxWidth()
                .background(c.surface)
                .padding(horizontal = 8.dp, vertical = 6.dp),
            horizontalArrangement = Arrangement.SpaceBetween,
            verticalAlignment = Alignment.CenterVertically,
        ) {
            TextButton(onClick = onClose) {
                Text("← Back", color = c.accent, fontFamily = GoogleSansText, fontWeight = FontWeight.Medium)
            }
            Text(
                text = title,
                color = c.text,
                fontFamily = GoogleSansDisplay,
                fontSize = 17.sp,
                fontWeight = FontWeight.SemiBold,
            )
            TextButton(onClick = { webViewRef?.reload() }) {
                Text("Reload", color = c.muted, fontFamily = GoogleSansText)
            }
        }
        HorizontalDivider(color = c.border)

        AndroidView(
            modifier = Modifier
                .weight(1f)
                .fillMaxWidth(),
            factory = { ctx ->
                val swipeLayout = SwipeRefreshLayout(ctx).apply {
                    layoutParams = ViewGroup.LayoutParams(
                        ViewGroup.LayoutParams.MATCH_PARENT,
                        ViewGroup.LayoutParams.MATCH_PARENT,
                    )
                }

                val webView = WebView(ctx).apply {
                    layoutParams = ViewGroup.LayoutParams(
                        ViewGroup.LayoutParams.MATCH_PARENT,
                        ViewGroup.LayoutParams.MATCH_PARENT,
                    )
                    settings.javaScriptEnabled = true
                    settings.domStorageEnabled = true
                    settings.databaseEnabled = true

                    webViewClient = object : WebViewClient() {
                        override fun shouldOverrideUrlLoading(
                            view: WebView?,
                            request: WebResourceRequest?,
                        ): Boolean {
                            val reqUri = request?.url ?: return false
                            val sameHost = reqUri.scheme == parsedBase.scheme &&
                                reqUri.host == parsedBase.host &&
                                reqUri.port == parsedBase.port
                            // Block navigation off the trusted SpotCheck Web origin
                            return !sameHost
                        }

                        override fun onPageFinished(view: WebView?, url: String?) {
                            swipeLayout.isRefreshing = false
                        }
                    }

                    if (WebViewFeature.isFeatureSupported(WebViewFeature.WEB_MESSAGE_LISTENER)) {
                        WebViewCompat.addWebMessageListener(
                            this,
                            "spotcheckHost",
                            setOf(trustedOrigin),
                        ) { _, message, _, isMainFrame, replyProxy ->
                            if (!isMainFrame) return@addWebMessageListener
                            val data = message.data ?: return@addWebMessageListener
                            val type = runCatching { JSONObject(data).optString("type") }.getOrNull()
                            if (type == "getToken") {
                                scope.launch {
                                    val reply = runCatching {
                                        val token = getAccessToken()
                                        JSONObject()
                                            .put("type", "token")
                                            .put("accessToken", token)
                                            .put("oidcIdentity", oidcIdentity)
                                            .put("colorScheme", themePreference.name.lowercase())
                                            .toString()
                                    }.getOrElse { err ->
                                        JSONObject()
                                            .put("type", "token")
                                            .put("error", err.message ?: "Token unavailable")
                                            .toString()
                                    }
                                    replyProxy.postMessage(reply)
                                }
                            }
                        }
                    }

                    loadUrl(fullUrl)
                }

                webViewRef = webView
                swipeLayout.setOnChildScrollUpCallback { _, _ -> webView.scrollY > 0 }
                swipeLayout.setOnRefreshListener { webView.reload() }
                swipeLayout.addView(webView)
                swipeLayout
            },
        )
    }
}
