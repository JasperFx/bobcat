plugins {
    kotlin("jvm")
}

// The JUnit Jupiter suite Bobcat.Supervisor.Tests drives the worker against (bobcat#982). Its
// classes are fixtures, each a case the client has to get right — most are red on purpose. Bobcat's
// tests select the classes they mean; nothing runs this suite whole except discovery.
dependencies {
    testImplementation(platform("org.junit:junit-bom:6.0.3"))
    testImplementation("org.junit.jupiter:junit-jupiter")
    testRuntimeOnly("org.junit.platform:junit-platform-launcher")
}

kotlin { jvmToolchain { languageVersion.set(JavaLanguageVersion.of(System.getProperty("java.specification.version").substringAfter("1.").toInt())) } }

tasks.test {
    useJUnitPlatform()
    // Only the supervisor runs these.
    enabled = false
}
