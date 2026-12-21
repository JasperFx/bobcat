// The JUnit Platform worker Bobcat's supervisor drives (bobcat#982), and the suite Bobcat's own
// tests drive it against. Versioned with the .NET client in src/Bobcat.Supervisor/JUnitPlatform,
// because the two halves of the protocol change together.
rootProject.name = "bobcat-jvm"

include("worker", "sample-suite")
