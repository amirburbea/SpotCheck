pluginManagement {
    repositories {
        google()
        mavenCentral()
        gradlePluginPortal()
    }
}

dependencyResolutionManagement {
    repositoriesMode.set(RepositoriesMode.FAIL_ON_PROJECT_REPOS)
    repositories {
        google()
        mavenCentral()
    }
}

rootProject.name = "SpotCheck"

include(":core-protocol")
include(":app")
// Uncomment as companion / pose / BLE modules split out:
// include(":core-pose")
// include(":core-ble")
// include(":app-companion")
