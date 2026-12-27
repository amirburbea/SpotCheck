plugins {
    alias(libs.plugins.android.library)
}

android {
    namespace = "app.spotcheck.ble"
    compileSdk = 37

    defaultConfig {
        minSdk = 34
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_21
        targetCompatibility = JavaVersion.VERSION_21
    }
}

dependencies {
    api(project(":core-protocol"))
    implementation(libs.kotlinx.coroutines.android)
}
