package bobcat.sample

import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assumptions.assumeTrue
import org.junit.jupiter.api.BeforeAll
import org.junit.jupiter.api.Disabled
import org.junit.jupiter.api.Nested
import org.junit.jupiter.api.RepeatedTest
import org.junit.jupiter.api.Tag
import org.junit.jupiter.api.Test
import org.junit.jupiter.api.TestInstance
import org.junit.jupiter.params.ParameterizedTest
import org.junit.jupiter.params.provider.ValueSource
import java.io.FileDescriptor
import java.io.FileOutputStream
import java.nio.file.Files
import java.nio.file.Paths

/** Where a fixture writes what it saw, for the .NET test to read back. */
private fun record(name: String, value: String) {
    val dir = System.getenv("BOBCAT_SAMPLE_OUT") ?: return
    Files.writeString(Paths.get(dir, name), value)
}

class Passing {
    @Test
    fun adds() {
        assertEquals(4, 2 + 2)
    }

    @Test
    fun `writes to stdout`() {
        // Both of these reach file descriptor 1 in an ordinary JVM. The worker owns stdout for its
        // protocol, so neither may break it.
        println("a test's own println")
        FileOutputStream(FileDescriptor.out).apply { write("raw bytes on fd 1, no newline".toByteArray()); flush() }
    }

    @Test
    fun `reads its lane`() {
        record("lane-${System.getenv("BOBCAT_SAMPLE_LANE") ?: "none"}-pid-${ProcessHandle.current().pid()}", "ran")
    }
}

class Failing {
    @Test
    fun `assertion fails`() {
        assertEquals(5, 2 + 2, "arithmetic")
    }

    @Test
    fun throws() {
        throw IllegalStateException("not an assertion")
    }
}

class Parameterized {
    @ParameterizedTest
    @ValueSource(ints = [1, 2, 3])
    fun `second row fails`(n: Int) {
        assertEquals(true, n != 2, "row $n")
    }

    @RepeatedTest(3)
    fun repeated() {
    }
}

class Outer {
    @Test
    fun outside() {
    }

    @Nested
    inner class Inner {
        @Test
        fun inside() {
        }
    }
}

/** Opt-in retry: fails the first time it runs in a state directory, passes after. */
// #region retry-tag
class Flaky {
    @Test
    @Tag("retry-2") // up to two attempts; the retry runs alone in a fresh JVM
    fun `fails once`() {
        val dir = System.getenv("BOBCAT_SAMPLE_STATE") ?: error("BOBCAT_SAMPLE_STATE is not set")
        val marker = Paths.get(dir, "flaky-ran-once")
        if (!Files.exists(marker)) {
            Files.writeString(marker, ProcessHandle.current().pid().toString())
            throw AssertionError("first attempt fails on purpose")
        }
    }
}
// #endregion retry-tag

class Slow {
    @Test
    fun sleeps() {
        Thread.sleep((System.getenv("BOBCAT_SAMPLE_SLEEP_MS") ?: "0").toLong())
    }
}

class Crashes {
    @Test
    fun `exits the jvm`() {
        if (System.getenv("BOBCAT_SAMPLE_CRASH") == "1") {
            System.err.println("about to call System.exit(17)")
            Runtime.getRuntime().halt(17)
        }
    }
}

@TestInstance(TestInstance.Lifecycle.PER_CLASS)
class BrokenSetup {
    @BeforeAll
    fun setUp() {
        throw IllegalStateException("the fixture could not start")
    }

    @Test
    fun first() {
    }

    @Test
    fun second() {
    }
}

class Skips {
    @Test
    @Disabled("not today")
    fun disabled() {
    }

    @Test
    fun `assumption fails`() {
        assumeTrue(false, "only on Tuesdays")
    }
}
