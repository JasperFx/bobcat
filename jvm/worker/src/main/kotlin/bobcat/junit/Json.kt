package bobcat.junit

/**
 * Just enough JSON for the protocol, so the worker brings no JSON library onto a classpath that
 * may already hold a different version of one.
 */
internal object Json {
    fun write(value: Any?): String = StringBuilder().also { append(it, value) }.toString()

    private fun append(out: StringBuilder, value: Any?) {
        when (value) {
            null -> out.append("null")
            is String -> string(out, value)
            is Boolean -> out.append(value)
            is Int, is Long -> out.append(value.toString())
            is Double -> if (value.isFinite()) out.append(value) else out.append("null")
            is Map<*, *> -> {
                out.append('{')
                var first = true
                for ((key, v) in value) {
                    if (v == null) continue
                    if (!first) out.append(',')
                    first = false
                    string(out, key.toString())
                    out.append(':')
                    append(out, v)
                }
                out.append('}')
            }
            is Iterable<*> -> {
                out.append('[')
                var first = true
                for (v in value) {
                    if (!first) out.append(',')
                    first = false
                    append(out, v)
                }
                out.append(']')
            }
            else -> string(out, value.toString())
        }
    }

    private fun string(out: StringBuilder, s: String) {
        out.append('"')
        for (c in s) {
            when (c) {
                '"' -> out.append("\\\"")
                '\\' -> out.append("\\\\")
                '\n' -> out.append("\\n")
                '\r' -> out.append("\\r")
                '\t' -> out.append("\\t")
                '\b' -> out.append("\\b")
                '\u000C' -> out.append("\\f")
                else -> if (c < ' ' || c == '\u2028' || c == '\u2029') {
                    out.append("\\u").append(String.format("%04x", c.code))
                } else {
                    out.append(c)
                }
            }
        }
        out.append('"')
    }

    /** Parses one JSON value; objects become maps, arrays lists, integers longs, other numbers doubles. */
    fun parse(text: String): Any? = Parser(text).run {
        val value = value()
        skipWhitespace()
        if (position != text.length) fail("trailing characters")
        value
    }

    private class Parser(val text: String) {
        var position = 0

        fun fail(why: String): Nothing = throw IllegalArgumentException("Invalid JSON at $position: $why")

        fun skipWhitespace() {
            while (position < text.length && text[position].isWhitespace()) position++
        }

        fun value(): Any? {
            skipWhitespace()
            if (position >= text.length) fail("unexpected end")
            return when (val c = text[position]) {
                '{' -> obj()
                '[' -> array()
                '"' -> string()
                't' -> literal("true", true)
                'f' -> literal("false", false)
                'n' -> literal("null", null)
                else -> if (c == '-' || c.isDigit()) number() else fail("unexpected '$c'")
            }
        }

        fun literal(word: String, result: Any?): Any? {
            if (!text.startsWith(word, position)) fail("expected $word")
            position += word.length
            return result
        }

        fun number(): Any {
            val start = position
            while (position < text.length && (text[position].isDigit() || text[position] in "+-.eE")) position++
            val literal = text.substring(start, position)
            return literal.toLongOrNull() ?: literal.toDoubleOrNull() ?: fail("bad number")
        }

        fun string(): String {
            position++ // opening quote
            val out = StringBuilder()
            while (true) {
                if (position >= text.length) fail("unterminated string")
                when (val c = text[position++]) {
                    '"' -> return out.toString()
                    '\\' -> {
                        if (position >= text.length) fail("unterminated escape")
                        when (val e = text[position++]) {
                            '"', '\\', '/' -> out.append(e)
                            'n' -> out.append('\n')
                            'r' -> out.append('\r')
                            't' -> out.append('\t')
                            'b' -> out.append('\b')
                            'f' -> out.append('\u000C')
                            'u' -> {
                                if (position + 4 > text.length) fail("short unicode escape")
                                out.append(text.substring(position, position + 4).toInt(16).toChar())
                                position += 4
                            }
                            else -> fail("bad escape '\\$e'")
                        }
                    }
                    else -> out.append(c)
                }
            }
        }

        fun array(): List<Any?> {
            position++
            val items = mutableListOf<Any?>()
            skipWhitespace()
            if (position < text.length && text[position] == ']') { position++; return items }
            while (true) {
                items.add(value())
                skipWhitespace()
                when (text.getOrNull(position++)) {
                    ',' -> continue
                    ']' -> return items
                    else -> fail("expected ',' or ']'")
                }
            }
        }

        fun obj(): Map<String, Any?> {
            position++
            val map = LinkedHashMap<String, Any?>()
            skipWhitespace()
            if (position < text.length && text[position] == '}') { position++; return map }
            while (true) {
                skipWhitespace()
                if (text.getOrNull(position) != '"') fail("expected a key")
                val key = string()
                skipWhitespace()
                if (text.getOrNull(position++) != ':') fail("expected ':'")
                map[key] = value()
                skipWhitespace()
                when (text.getOrNull(position++)) {
                    ',' -> continue
                    '}' -> return map
                    else -> fail("expected ',' or '}'")
                }
            }
        }
    }
}
