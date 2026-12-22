plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.android")
    id("org.jetbrains.kotlin.plugin.compose")
}

val coreCommit = rootProject.file("../native/fceumm.commit").readText().trim()
require(coreCommit.matches(Regex("[0-9a-f]{40}")))

android {
    namespace = "dev.gamesimulation.fc"
    compileSdk = 36
    ndkVersion = "28.2.13676358"

    defaultConfig {
        applicationId = "dev.gamesimulation.fc"
        minSdk = 26
        targetSdk = 36
        versionCode = 7
        versionName = "0.7.0"
        ndk { abiFilters += setOf("arm64-v8a", "x86_64") }
        externalNativeBuild {
            ndkBuild { arguments += "CORE_COMMIT=$coreCommit" }
        }
        buildConfigField("String", "CORE_COMMIT", "\"$coreCommit\"")
    }

    externalNativeBuild {
        ndkBuild { path = file("src/main/jni/Android.mk") }
    }
    buildFeatures {
        compose = true
        buildConfig = true
    }
}

kotlin { jvmToolchain(17) }

dependencies {
    implementation(platform("androidx.compose:compose-bom:2025.10.01"))
    implementation("androidx.activity:activity-compose:1.11.0")
    implementation("androidx.compose.material3:material3")
    testImplementation("junit:junit:4.13.2")
}
