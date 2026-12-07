# BobcatConfigurationException

`Bobcat.Engine.BobcatConfigurationException` in the `Bobcat` package.

A Bobcat run is set up in a way it can't work with. Bobcat says what's wrong up front, instead of failing later with a cryptic error from somewhere else.

Today Bobcat throws it when it reads the test ledger (`TestLedger.Load` or `TestLedger.FromJson`), the file of test durations the supervisor balances its lanes on:

- `the ledger file was empty`: the file exists, but it holds no ledger. A missing file is fine, and reads as an empty ledger. An empty one isn't.
- `the ledger file is version N, newer than this Bobcat reads (version M); upgrade Bobcat to fold it`: a newer Bobcat wrote the file, typically on another machine or in an earlier CI run.

## What to do

- For an empty ledger, delete the file, or fix whatever truncated it, such as a CI step that uploads the artifact before the run wrote it. The next run starts a fresh ledger.
- For a newer ledger, upgrade Bobcat (and the `bobcat` tool) here to the version that wrote it, so every machine that shares the ledger reads the same format.

## Related

- [Durations from the last run: the ledger as a CI artifact](/parallel-ready-suites#durations-from-the-last-run-the-ledger-as-a-ci-artifact)
- [Version Compatibility](/compatibility)

<AiSkillCallout covers="Bobcat.Engine.BobcatConfigurationException" />
