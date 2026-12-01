# Contributing

Thanks for helping! Bug reports, device compatibility notes, docs and code are all welcome.

## Ground rules

- **Remote rendering only.** The project streams frames rendered on the PC. Please don't propose
  features that claim to give phone apps direct access to PC GPU or RAM; that isn't possible over USB.
- **One protocol, three implementations.** [`protocol/spec.md`](protocol/spec.md) is authoritative.
  The TypeScript reference (`tools/`), the C# host and the Kotlin client must agree. A protocol
  change needs:
  1. a spec update (bump `version` only for breaking changes),
  2. the TS reference + tests,
  3. the C# and Kotlin changes + tests,
  4. shared test vectors where crypto or byte layouts are involved.
- **Latency is a feature.** Don't add buffering, queues or blocking work on the session receive loop
  or the decode path without numbers to show it is harmless. Encoder restarts must never be awaited
  on the receive loop.
- **No secrets in plaintext.** Tokens go through DPAPI or the Android Keystore. Never log tokens,
  device ids, PINs or file paths containing user names.

## Development setup

| Part | Toolchain | Check before pushing |
|---|---|---|
| `tools/` | Node 22 | `npm ci && npm run typecheck && npm test` |
| `host/` | .NET 8 SDK (Windows for full runtime; libraries and tests build anywhere) | `dotnet format host/UsbPcGpuBridge.sln analyzers --verify-no-changes --severity error` and `dotnet test host/UsbPcGpuBridge.sln` |
| `android/` | JDK 17, Android SDK 34, Gradle 8.9 | `gradle ktlintCheck lintDebug testDebugUnitTest assembleDebug` |

See [docs/development.md](docs/development.md) for running a host and phone together, the loopback
test harness and release signing.

## Style

- **C#:** nullable enabled, file-scoped namespaces, records for immutable messages, `async` all the
  way down, and `CancellationToken` on every I/O method. Inside `UsbPcGpuBridge.*` write
  `System.Text.Encoding.UTF8`, because the `UsbPcGpuBridge.Encoding` namespace shadows it. JSON
  always goes through `ProtocolJson.Options` (camelCase).
- **Kotlin:** ktlint (`android_studio` style, configured in `.editorconfig`), coroutines with
  structured concurrency, and **rethrow `CancellationException`** before any generic `catch`. UI
  state is exposed as `StateFlow` from the ViewModel, and composables stay stateless where practical.
- **Tests:** every bug fix gets a regression test. Use injected clocks, not `sleep`. Format numbers
  culture-invariantly in assertions.

## Pull requests

1. Fork and branch from `main`.
2. Keep PRs focused, and describe user-visible changes plus how you tested them (device, GPU,
   Android version).
3. CI must be green. New dependencies need a line in `THIRD_PARTY_NOTICES.md`.
4. By contributing you agree your work is licensed under the [MIT License](LICENSE).

## Reporting device issues

Use the *Bug report* template and attach:
- the folder the host's **Export diagnostics** creates (status plus the bridge app's own logcat lines; other apps' logs are excluded). Look it over before attaching;
- the phone's Help → **Copy diagnostics** text.
