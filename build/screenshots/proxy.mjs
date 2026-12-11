// The publishers' way into the screenshot console (build/screenshots/README.md): every run, runner, build report and
// Event Model push the demo makes goes through this proxy, which rewrites where on this machine it came from before the
// console stores it. The browser talks to the console directly.
//
//   node proxy.mjs <listen port> <console url>
//
// SHOTS_REAL_ROOT   the checkout the demo runs from
// SHOTS_FAKE_ROOT   a throwaway checkout whose git remote is JasperFx/bobcat; `repository` and `root` values move there,
//                   so the console still reads the repository as JasperFx/bobcat
// SHOTS_HOME        this machine's home folder
//
// Every other string naming the checkout (a stack frame, an attachment, a test host's path) reads /code/bobcat, a
// branch reads main, and anything under the home folder reads ~. A body that still names the home folder or the user
// after that is refused rather than stored, so a leak fails the run instead of ending up in a picture.
import http from 'node:http'
import os from 'node:os'

const [listenPort, target] = process.argv.slice(2)
if (!listenPort || !target) {
  console.error('usage: node proxy.mjs <listen port> <console url>')
  process.exit(2)
}

const realRoot = process.env.SHOTS_REAL_ROOT
const fakeRoot = process.env.SHOTS_FAKE_ROOT
const home = process.env.SHOTS_HOME ?? os.homedir()
const user = os.userInfo().username
if (!realRoot || !fakeRoot) {
  console.error('SHOTS_REAL_ROOT and SHOTS_FAKE_ROOT are required')
  process.exit(2)
}

const displayRoot = '/code/bobcat'
const locationKeys = new Set(['repository', 'root'])

const replaceAll = (value, from, to) => value.split(from).join(to)

const rewriteString = (value, key) => {
  if (typeof value !== 'string') return value
  if (key === 'branch') return value.length > 0 ? 'main' : value
  if (locationKeys.has(key) && value.startsWith(realRoot)) return fakeRoot + value.slice(realRoot.length)
  let text = replaceAll(value, realRoot, displayRoot)
  text = replaceAll(text, home, '~')
  return text
}

const rewrite = (node, key) => {
  if (Array.isArray(node)) return node.map((x) => rewrite(x, key))
  if (node && typeof node === 'object') {
    const out = {}
    for (const [k, v] of Object.entries(node)) out[k] = rewrite(v, k)
    return out
  }
  return rewriteString(node, key)
}

const leaks = (text) => text.includes(home) || new RegExp(`\\b${user}\\b`).test(text)

const server = http.createServer(async (req, res) => {
  const url = new URL(req.url, target)
  for (const [k, v] of [...url.searchParams]) url.searchParams.set(k, rewriteString(v, k))

  const chunks = []
  for await (const chunk of req) chunks.push(chunk)
  let body = Buffer.concat(chunks)

  if (body.length > 0) {
    try {
      body = Buffer.from(JSON.stringify(rewrite(JSON.parse(body.toString('utf8')))))
    } catch {
      // Not JSON after all: the string replacements still apply.
      body = Buffer.from(rewriteString(body.toString('utf8')))
    }
  }

  if (leaks(body.toString('utf8')) || leaks(url.toString())) {
    console.error(`refused ${req.method} ${url.pathname}: it still names this machine's user or home folder`)
    res.writeHead(422).end()
    return
  }

  const headers = { ...req.headers, host: url.host }
  delete headers['content-length']
  if (body.length > 0) headers['content-length'] = String(body.length)

  const upstream = http.request(url, { method: req.method, headers }, (answer) => {
    res.writeHead(answer.statusCode ?? 502, answer.headers)
    // Piped as it arrives: a runner's commands are a server-sent event stream that never ends.
    answer.pipe(res)
  })
  upstream.on('error', () => {
    if (!res.headersSent) res.writeHead(502)
    res.end()
  })
  // A runner that goes away closes its command stream; let the console see it go.
  res.on('close', () => upstream.destroy())
  upstream.end(body)
})

server.listen(Number(listenPort), '127.0.0.1', () => console.log(`proxy on ${listenPort} -> ${target}`))
