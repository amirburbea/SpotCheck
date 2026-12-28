import java.util.Properties

plugins {
    alias(libs.plugins.android.application)
    alias(libs.plugins.kotlin.compose)
}

val localProps = Properties().apply {
    val file = rootProject.file("local.properties")
    if (file.exists()) {
        file.inputStream().use { load(it) }
    }
}

fun localProp(key: String, default: String): String =
    localProps.getProperty(key)?.trim()?.takeIf { it.isNotEmpty() } ?: default

val oidcAuthority = localProp("oidc.authority", "")
val oidcClientId = localProp("oidc.clientId", "")
val oidcScope = localProp("oidc.scope", "openid profile offline_access")
val oidcRedirectScheme = localProp("oidc.redirectScheme", "app.spotcheck")
val oidcRedirectUri = localProp("oidc.redirectUri", "$oidcRedirectScheme://auth/callback")

android {
    namespace = "app.spotcheck"
    compileSdk = 37

    defaultConfig {
        applicationId = "app.spotcheck"
        minSdk = 33
        targetSdk = 37
        versionCode = 1
        versionName = "0.1.0-alpha"

        manifestPlaceholders["appAuthRedirectScheme"] = oidcRedirectScheme

        buildConfigField("String", "OIDC_AUTHORITY", "\"$oidcAuthority\"")
        buildConfigField("String", "OIDC_CLIENT_ID", "\"$oidcClientId\"")
        buildConfigField("String", "OIDC_SCOPE", "\"$oidcScope\"")
        buildConfigField("String", "OIDC_REDIRECT_URI", "\"$oidcRedirectUri\"")
    }

    buildTypes {
        release {
            isMinifyEnabled = false
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_21
        targetCompatibility = JavaVersion.VERSION_21
    }

    testOptions.unitTests.isReturnDefaultValues = true

    buildFeatures {
        compose = true
        buildConfig = true
    }
}

dependencies {
    implementation(project(":core-protocol"))
    implementation(project(":core-ble"))
    implementation(libs.kotlinx.coroutines.android)
    implementation(libs.androidx.core.ktx)
    implementation(libs.androidx.lifecycle.runtime.ktx)
    implementation(libs.androidx.activity.compose)

    implementation(platform(libs.androidx.compose.bom))
    implementation(libs.androidx.compose.ui)
    implementation(libs.androidx.compose.ui.graphics)
    implementation(libs.androidx.compose.material3)

    implementation(libs.androidx.camera.core)
    implementation(libs.androidx.camera.camera2)
    implementation(libs.androidx.camera.lifecycle)
    implementation(libs.androidx.window)
    implementation(libs.okhttp)
    implementation(libs.mediapipe.tasks.vision)
    implementation(libs.androidx.biometric)
    implementation(libs.appauth)
    implementation(libs.androidx.webkit)

    testImplementation(libs.okhttp.mockwebserver) // Brings JUnit 4.
}
