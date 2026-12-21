package bobcat.junit

import org.junit.platform.engine.DiscoverySelector
import org.junit.platform.engine.TestEngine
import org.junit.platform.engine.TestExecutionResult
import org.junit.platform.engine.discovery.DiscoverySelectors
import org.junit.platform.engine.reporting.ReportEntry
import org.junit.platform.engine.support.descriptor.ClassSource
import org.junit.platform.engine.support.descriptor.MethodSource
import org.junit.platform.launcher.Launcher
import org.junit.platform.launcher.TestExecutionListener
import org.junit.platform.launcher.TestIdentifier
import org.junit.platform.launcher.TestPlan
import org.junit.platform.launcher.core.LauncherDiscoveryRequestBuilder
import org.junit.platform.launcher.core.LauncherFactory
import java.nio.file.Path
import java.util.ServiceLoader
import java.util.concurrent.TimeoutException

/**
 * Discovers and runs tests through JUnit Platform's Launcher API.
 *
 * **What the supervisor schedules is a "unit"**, not every node JUnit reports. A unit is a test
 * known before anything runs: a static test method, or a container with no static children — a
 * `@ParameterizedTest`, `@RepeatedTest` or `@TestFactory` method, whose invocations exist only
 * once it runs, or an engine's spec class whose tests are registered dynamically. Its unique id is
 * what a retry selects, so a parameterized test is retried whole, every invocation, and its verdict
 * is the worst of its invocations: one failing row is never hidden behind a later passing one.
 */
internal class Worker(private val roots: List<Path>, private val wire: Wire) {
    private val launcher: Launcher = LauncherFactory.create()

    fun ready(): Map<String, Any?> = mapOf(
        "event" to "ready",
        "protocol" to PROTOCOL_VERSION,
        "pid" to ProcessHandle.current().pid(),
        "java" to System.getProperty("java.version"),
        "platform" to Launcher::class.java.`package`?.implementationVersion,
        "engines" to engines(),
        "scanRoots" to roots.map { it.toString() }
    )

    private fun engines(): List<String> = try {
        ServiceLoader.load(TestEngine::class.java).map { it.id }
    } catch (_: Throwable) {
        emptyList()
    }

    fun discover(id: Any?) {
        try {
            val plan = launcher.discover(request(DiscoverySelectors.selectClasspathRoots(roots.toSet())))
            val tree = Tree(plan)
            wire.send(
                mapOf(
                    "event" to "discovered",
                    "id" to id,
                    "tests" to tree.staticUnits().map { describe(it) }
                )
            )
        } catch (e: Throwable) {
            wire.send(mapOf("event" to "error", "id" to id, "message" to "Discovery failed: ${e.javaClass.name}: ${e.message}", "stackTrace" to e.stackTraceToString()))
        }
    }

    fun run(id: Any?, uids: List<String>?) {
        val listener = Listener(wire, uids?.toSet())
        try {
            val selectors: List<DiscoverySelector> = if (uids == null) {
                DiscoverySelectors.selectClasspathRoots(roots.toSet())
            } else {
                resolve(uids, listener).map { DiscoverySelectors.selectUniqueId(it) }
            }

            if (selectors.isNotEmpty()) launcher.execute(request(selectors), listener)
        } catch (e: Throwable) {
            wire.send(mapOf("event" to "error", "id" to id, "message" to "The run failed: ${e.javaClass.name}: ${e.message}", "stackTrace" to e.stackTraceToString()))
        }

        wire.send(
            mapOf(
                "event" to "runFinished",
                "id" to id,
                "requested" to uids?.size,
                "unknown" to listener.unknown,
                "reported" to listener.reported
            )
        )
    }

    /**
     * The requested uids worth running. A uid that resolves to nothing is a critical discovery issue
     * on JUnit 6, and `discover` throws for the whole selection, so one test renamed since discovery
     * would cost every test that WAS found. The selection is resolved together first; only when that
     * throws is each uid resolved alone, which names the culprits. A uid that could not be resolved
     * is reported unknown (the client calls it indeterminate); any other critical issue on a uid of
     * its own — a malformed test method, say — is that test's error.
     */
    private fun resolve(uids: List<String>, listener: Listener): List<String> {
        try {
            val plan = Tree(launcher.discover(request(uids.map { DiscoverySelectors.selectUniqueId(it) })))
            val (found, missing) = uids.partition { it in plan }
            listener.unknown = missing
            return found
        } catch (_: Throwable) {
            // Fall through to one at a time.
        }

        val found = mutableListOf<String>()
        val missing = mutableListOf<String>()
        for (uid in uids) {
            try {
                val plan = Tree(launcher.discover(request(listOf(DiscoverySelectors.selectUniqueId(uid)))))
                if (uid in plan) found.add(uid) else missing.add(uid)
            } catch (e: Throwable) {
                if (e.message?.contains("could not be resolved") == true) {
                    missing.add(uid)
                } else {
                    listener.discoveryFailed(uid, e)
                }
            }
        }

        listener.unknown = missing
        return found
    }

    private fun request(selectors: List<DiscoverySelector>) =
        LauncherDiscoveryRequestBuilder.request().selectors(selectors).build()
}

/** The plan as a tree the worker can walk up and down, dynamic tests included once registered. */
internal class Tree(plan: TestPlan) {
    private val byId = LinkedHashMap<String, TestIdentifier>()
    private val children = HashMap<String, MutableList<String>>()

    init {
        fun add(identifier: TestIdentifier) {
            byId[identifier.uniqueId] = identifier
            for (child in plan.getChildren(identifier)) {
                children.getOrPut(identifier.uniqueId) { mutableListOf() }.add(child.uniqueId)
                add(child)
            }
        }
        plan.roots.forEach { add(it) }
    }

    operator fun contains(uid: String) = byId.containsKey(uid)
    operator fun get(uid: String): TestIdentifier? = byId[uid]

    fun register(identifier: TestIdentifier) {
        byId[identifier.uniqueId] = identifier
        identifier.parentId.ifPresent { parent -> children.getOrPut(parent) { mutableListOf() }.add(identifier.uniqueId) }
    }

    fun parentOf(uid: String): String? = byId[uid]?.parentId?.orElse(null)

    /** Tests known before anything runs; see [Worker]. An engine root is never one. */
    fun staticUnits(): List<TestIdentifier> = byId.values.filter { id ->
        id.isTest || (id.isContainer && id.parentId.isPresent && children[id.uniqueId].isNullOrEmpty() && id.source.isPresent)
    }

    fun descendants(uid: String): Sequence<String> = sequence {
        for (child in children[uid].orEmpty()) {
            yield(child)
            yieldAll(descendants(child))
        }
    }
}

internal fun describe(id: TestIdentifier): Map<String, Any?> {
    val source = id.source.orElse(null)
    return mapOf(
        "uid" to id.uniqueId,
        "displayName" to displayNameOf(id),
        "junitDisplayName" to id.displayName,
        "testClass" to when (source) {
            is MethodSource -> source.className
            is ClassSource -> source.className
            else -> null
        },
        "testMethod" to (source as? MethodSource)?.methodName,
        "tags" to id.tags.map { it.name },
        "kind" to if (id.isTest) "test" else "container"
    )
}

/**
 * A name that is unique and stable for the ledger, which keys durations by display name: Jupiter's
 * own display name is the bare method (`test()`), shared by every class that has one. The
 * parameter list keeps overloads apart.
 */
internal fun displayNameOf(id: TestIdentifier): String = when (val source = id.source.orElse(null)) {
    is MethodSource -> "${source.className}.${source.methodName}(${simpleTypes(source.methodParameterTypes)})"
    is ClassSource -> if (id.isTest) "${source.className}/${id.displayName}" else source.className
    else -> id.displayName
}

private fun simpleTypes(parameterTypes: String?): String =
    parameterTypes.orEmpty().split(',').map { it.trim() }.filter { it.isNotEmpty() }
        .joinToString(", ") { it.substringAfterLast('.') }

/**
 * Folds JUnit's events into one verdict per unit and streams them. Runs on the engine's threads, so
 * every mutation is under one lock.
 */
internal class Listener(private val wire: Wire, private val requested: Set<String>?) : TestExecutionListener {
    private val lock = Any()
    private lateinit var tree: Tree
    private val units = LinkedHashSet<String>()
    private val started = HashMap<String, Long>()
    private val finished = HashSet<String>()
    private val folded = HashMap<String, Verdict>()

    /**
     * Requested uids that resolved to nothing: the test was renamed, deleted, or never existed.
     * Said by name, so the client reports them rather than waiting for results that never come.
     */
    var unknown: List<String> = emptyList()
    var reported = 0
        private set

    override fun testPlanExecutionStarted(testPlan: TestPlan): Unit = synchronized(lock) {
        tree = Tree(testPlan)
        if (requested == null) {
            tree.staticUnits().forEach { units.add(it.uniqueId) }
        } else {
            requested.filterTo(units) { it in tree }
        }
    }

    override fun dynamicTestRegistered(testIdentifier: TestIdentifier) = synchronized(lock) {
        tree.register(testIdentifier)
    }

    override fun executionStarted(testIdentifier: TestIdentifier) = synchronized(lock) {
        val uid = testIdentifier.uniqueId
        if (uid in units) {
            started[uid] = System.nanoTime()
            wire.send(mapOf("event" to "started") + describe(testIdentifier))
        }
    }

    override fun executionSkipped(testIdentifier: TestIdentifier, reason: String) = synchronized(lock) {
        val uid = testIdentifier.uniqueId
        val verdict = Verdict("skipped", message = reason)
        when {
            uid in units -> finish(testIdentifier, verdict)
            unitOf(uid) != null -> fold(unitOf(uid)!!, verdict, testIdentifier)
            else -> {
                // A skipped container never reports its children: every unit under it is skipped.
                for (child in tree.descendants(uid).filter { it in units && it !in finished }.toList()) {
                    tree[child]?.let { finish(it, verdict) }
                }
            }
        }
    }

    override fun executionFinished(testIdentifier: TestIdentifier, result: TestExecutionResult) = synchronized(lock) {
        val uid = testIdentifier.uniqueId
        val own = Verdict.of(result)
        when {
            uid in units -> {
                val children = folded.remove(uid)
                val verdict = when {
                    children == null -> own
                    own.state != "passed" && own.severity >= children.severity -> own
                    else -> children
                }
                finish(testIdentifier, verdict)
            }
            unitOf(uid) != null -> fold(unitOf(uid)!!, own, testIdentifier)
            testIdentifier.isTest -> {
                // A test nobody asked for ran. Reported under its own uid, so the client's filter
                // guard sees exactly what happened instead of a run that quietly did more.
                finish(testIdentifier, own)
            }
            own.state != "passed" -> {
                // A container failed (a @BeforeAll threw, a class could not be instantiated): its
                // units never ran, and JUnit reports nothing for them. Each gets the container's
                // failure, so a reader sees why rather than an indeterminate silence.
                val because = own.copy(
                    message = "${testIdentifier.displayName} failed before this test could run: ${own.message ?: own.errorType}"
                )
                for (child in tree.descendants(uid).filter { it in units && it !in finished }.toList()) {
                    tree[child]?.let { finish(it, because) }
                }
            }
        }
    }

    override fun reportingEntryPublished(testIdentifier: TestIdentifier, entry: ReportEntry) {
        // Report entries are a test's own diagnostics; they go where its println goes.
        System.err.println("[${testIdentifier.displayName}] $entry")
    }

    /** A requested test whose own discovery failed: reported as its error, under the uid asked for. */
    fun discoveryFailed(uid: String, error: Throwable) = synchronized(lock) {
        if (!finished.add(uid)) return@synchronized
        reported++
        wire.send(
            mapOf(
                "event" to "finished",
                "uid" to uid,
                "displayName" to uid,
                "state" to "error",
                "errorType" to error.javaClass.name,
                "message" to "Discovery failed for this test: ${error.message}",
                "stackTrace" to error.stackTraceToString().take(64 * 1024)
            )
        )
    }

    private fun unitOf(uid: String): String? {
        var current: String? = tree.parentOf(uid)
        while (current != null) {
            if (current in units) return current
            current = tree.parentOf(current)
        }
        return null
    }

    private fun fold(unit: String, verdict: Verdict, child: TestIdentifier) {
        val named = if (verdict.message != null && verdict.state != "passed" && verdict.state != "skipped") {
            verdict.copy(message = "[${child.displayName}] ${verdict.message}")
        } else {
            verdict
        }

        val existing = folded[unit]
        folded[unit] = if (existing == null || named.severity > existing.severity) named else existing
    }

    private fun finish(identifier: TestIdentifier, verdict: Verdict) {
        val uid = identifier.uniqueId
        if (!finished.add(uid)) return
        reported++

        val start = started[uid]
        wire.send(
            mapOf("event" to "finished") + describe(identifier) + mapOf(
                "state" to verdict.state,
                "durationMs" to start?.let { (System.nanoTime() - it) / 1_000_000.0 },
                "errorType" to verdict.errorType,
                "message" to verdict.message,
                "stackTrace" to verdict.stackTrace
            )
        )
    }
}

internal data class Verdict(
    val state: String,
    val errorType: String? = null,
    val message: String? = null,
    val stackTrace: String? = null
) {
    /** Skipped below passed below anything that did not pass: a fold can never collapse to a pass. */
    val severity: Int
        get() = when (state) {
            "skipped" -> 0
            "passed" -> 1
            else -> 2
        }

    companion object {
        private const val STACK_LIMIT = 64 * 1024

        fun of(result: TestExecutionResult): Verdict {
            val error = result.throwable.orElse(null)
            return when (result.status) {
                TestExecutionResult.Status.SUCCESSFUL -> Verdict("passed")
                // An aborted test is an assumption that did not hold: JUnit's own word for skipped.
                TestExecutionResult.Status.ABORTED -> Verdict("skipped", message = error?.message)
                else -> Verdict(
                    state = when (error) {
                        is AssertionError -> "failed"
                        is TimeoutException -> "timeout"
                        else -> "error"
                    },
                    errorType = error?.javaClass?.name,
                    message = error?.message ?: error?.javaClass?.name,
                    stackTrace = error?.stackTraceToString()?.take(STACK_LIMIT)
                )
            }
        }
    }
}
