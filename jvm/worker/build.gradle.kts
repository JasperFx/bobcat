import org.jetbrains.kotlin.gradle.dsl.JvmTarget
import org.jetbrains.kotlin.gradle.dsl.KotlinVersion

plugins {
    kotlin("jvm")
}

// The worker runs on the CONSUMER's test runtime classpath, so it brings as little as it can:
// JUnit Platform's launcher comes from the suite (it must match the suite's engines), and no JSON
// library, so nothing can clash with the suite's own Jackson or kotlinx.serialization.
//
// Kotlin's standard library is the one thing it cannot do without. It is bundled into the jar, and
// the client puts the jar LAST on the classpath: a Kotlin suite's own stdlib wins, and a Java suite
// with none still has one. The API level is held at 2.2 (the oldest Kotlin 2.5 compiles for, and JUnit 6's own Kotlin floor).
dependencies {
    compileOnly(platform("org.junit:junit-bom:6.0.3"))
    compileOnly("org.junit.platform:junit-platform-launcher")
}

kotlin {
    compilerOptions {
        jvmTarget.set(JvmTarget.JVM_17)   // JUnit 6's own floor
        apiVersion.set(KotlinVersion.KOTLIN_2_2)
        languageVersion.set(KotlinVersion.KOTLIN_2_2)
    }
}

java {
    sourceCompatibility = JavaVersion.VERSION_17
    targetCompatibility = JavaVersion.VERSION_17
}

tasks.jar {
    archiveFileName.set("bobcat-junit-worker.jar")
    manifest { attributes("Main-Class" to "bobcat.junit.WorkerMainKt") }
    from(configurations.runtimeClasspath.map { cp -> cp.map { if (it.isDirectory) it else zipTree(it) } }) {
        exclude("META-INF/*.SF", "META-INF/*.DSA", "META-INF/*.RSA", "META-INF/versions/**", "module-info.class")
    }
    duplicatesStrategy = DuplicatesStrategy.EXCLUDE
}
