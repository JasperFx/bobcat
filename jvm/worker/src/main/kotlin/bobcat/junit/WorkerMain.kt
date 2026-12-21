package bobcat.junit

import java.io.FileDescriptor
import java.io.FileOutputStream
import java.io.PrintStream
import java.nio.file.Files
import java.nio.file.Path
import java.nio.file.Paths
import java.util.concurrent.LinkedBlockingQueue
import kotlin.concurrent.thread
import kotlin.system.exitProcess

/**
 * Bobcat's JUnit Platform worker (bobcat#982): one JVM the supervisor drives over stdin/stdout.
 *
 * The protocol, version [PROTOCOL_VERSION]:
 *
 * - **Requests**, one JSON object per line on stdin: `{"id":1,"command":"discover"}`,
 *   `{"id":2,"command":"run","uids":[...]}` (omit `uids` to run everything), `{"command":"exit"}`.
 * - **Events**, one per line on stdout, each line [PREFIX] followed by a JSON object with an
 *   `event`: `ready` once at start, `discovered` answering a discover, `started` / `finished` per
 *   test, and `runFinished` answering a run. A request the worker cannot serve answers `error`.
 *
 * Stdout belongs to the protocol. `System.out` is pointed at stderr before any test class loads, so
 * a test's `println` lands with the rest of its diagnostics; the prefix is what lets the client
 * ignore anything that still reaches file descriptor 1 some other way (native code, a library that
 * opened it itself).
 *
 * When stdin closes without an `exit`, the supervisor is gone: the worker halts rather than finish
 * a run nobody will read. That is MTP's `--exit-on-process-exit`, without needing the parent's pid.
 */
const val PROTOCOL_VERSION = 1
const val PREFIX = "@@bobcat-junit "

fun main(args: Array<String>) {
    val protocol = PrintStream(FileOutputStream(FileDescriptor.out), true, Charsets.UTF_8)
    System.setOut(System.err)

    val wire = Wire(protocol)
    val roots = scanRoots(args)

    val worker = try {
        Worker(roots, wire)
    } catch (e: Throwable) {
        // NoClassDefFoundError for org.junit.platform.launcher.* is the usual one: the suite's
        // classpath does not carry junit-platform-launcher, which Gradle 9 no longer adds itself.
        wire.send(
            mapOf(
                "event" to "error",
                "message" to "The JUnit Platform launcher could not be loaded (${e.javaClass.name}: ${e.message}). " +
                    "Add testRuntimeOnly(\"org.junit.platform:junit-platform-launcher\") to the suite's build."
            )
        )
        exitProcess(3)
    }

    val requests = LinkedBlockingQueue<Map<String, Any?>>()
    thread(isDaemon = true, name = "bobcat-junit-stdin") {
        val reader = System.`in`.bufferedReader(Charsets.UTF_8)
        while (true) {
            val line = try {
                reader.readLine()
            } catch (_: Exception) {
                null
            } ?: break

            if (line.isBlank()) continue
            val request = try {
                @Suppress("UNCHECKED_CAST")
                Json.parse(line) as? Map<String, Any?>
            } catch (e: Exception) {
                null
            }

            if (request == null) {
                wire.send(mapOf("event" to "error", "message" to "Not a request: $line"))
                continue
            }

            requests.put(request)
        }

        // The supervisor closed our input or died. An orderly exit request is served first if it is
        // already queued; anything still running is abandoned.
        requests.put(mapOf("command" to "eof"))
        thread(isDaemon = true, name = "bobcat-junit-halt") {
            Thread.sleep(2_000)
            Runtime.getRuntime().halt(0)
        }
    }

    wire.send(worker.ready())

    while (true) {
        val request = requests.take()
        val id = request["id"]
        when (request["command"]) {
            "discover" -> worker.discover(id)
            "run" -> {
                @Suppress("UNCHECKED_CAST")
                val uids = (request["uids"] as? List<Any?>)?.map { it.toString() }
                worker.run(id, uids)
            }
            "exit" -> exitProcess(0)
            "eof" -> Runtime.getRuntime().halt(0)
            else -> wire.send(mapOf("event" to "error", "id" to id, "message" to "Unknown command '${request["command"]}'"))
        }
    }
}

/**
 * Where discovery looks: `--scan-root <dir>` (repeatable) and `--scan-roots-file <file>`, one path a
 * line. With neither, every directory on the classpath — the jars are dependencies, the directories
 * are the build's own output.
 */
private fun scanRoots(args: Array<String>): List<Path> {
    val roots = mutableListOf<Path>()
    var i = 0
    while (i < args.size) {
        when (args[i]) {
            "--scan-root" -> roots.add(Paths.get(args[++i]))
            "--scan-roots-file" -> Files.readAllLines(Paths.get(args[++i]))
                .map { it.trim() }
                .filter { it.isNotEmpty() }
                .forEach { roots.add(Paths.get(it)) }
        }
        i++
    }

    if (roots.isEmpty()) {
        System.getProperty("java.class.path").split(java.io.File.pathSeparator)
            .filter { it.isNotBlank() }
            .map { Paths.get(it) }
            .filterTo(roots) { Files.isDirectory(it) }
    }

    return roots.filter { Files.isDirectory(it) }
}

/** The protocol's one writer. Every event is one line, written whole, under one lock. */
internal class Wire(private val out: PrintStream) {
    fun send(event: Map<String, Any?>) {
        val line = PREFIX + Json.write(event)
        synchronized(this) {
            out.print(line)
            out.print('\n')
            out.flush()
        }
    }
}
