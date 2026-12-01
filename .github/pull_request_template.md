## What & why

<!-- What does this change and why? Link issues with "Fixes #123". -->

## How was it tested?

- [ ] `tools`: `npm test`
- [ ] `host`: `dotnet test host/UsbPcGpuBridge.sln`
- [ ] `android`: `gradle ktlintCheck lintDebug testDebugUnitTest`
- [ ] Manually on: <!-- GPU / phone / Android version -->

## Checklist

- [ ] Protocol changes are reflected in `protocol/spec.md` **and** all three implementations
- [ ] New behaviour has tests; bug fixes have a regression test
- [ ] No secrets, tokens or device ids are logged
- [ ] New dependencies are listed in `THIRD_PARTY_NOTICES.md`
- [ ] User-facing docs updated (README / docs/)
