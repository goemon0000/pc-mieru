# Which tests to run when

Three tiers, since 2026-12-30. A result always says which tier it is from. Only a full run (tier 3) of a commit is called "green".

Times are from a full run on 4 threads (2026-12-24 and 25); all of it took 25 to 41 minutes, depending on what else the PC was doing.

## 1. Every change

- The tests of what you changed: `dotnet test tests/PcMieru.<Project>.Tests -c Release --filter "FullyQualifiedName~<Class>"`, or the Python tests of the `usb/` folder you touched.
- The pull request's CI, all three jobs (about 10 minutes): everything that needs no real machine, the GUI smoke, the published zip and its delta, the USB edition's Python tests.
- A changed test: run it, and see it fail against the code without the fix (or with the fault put back).

## 2. Before the merge, when the change touches it

| What changed | Also run | Time |
|---|---|---|
| Layout, controls, fonts, a translated text | `Category=RealMachine` of `Gui`: `PseudoLocaleLayoutTests`, `TranslatedLayoutTests`, `UiFitReportTests` | 3 min, 1 min, 3 min |
| CPU, memory, recording or system checks | `Category=RealMachine` of `Checks`, with `-- xUnit.ParallelizeTestCollections=false` | 1.5 min |
| GPU check, drawing with D3D11 | `Category=Warp`, alone; `GpuTabRealMachineTests` | 1 min |
| Processes, services, startup, hardware reading | `Category=RealMachine` of `Core` (the `NetMeter` ones need an elevated shell) | 0.5 min |
| Update, swap, recovery, publish | all of `Update`, `RealMachine` included | 4 min |
| What the USB edition shows, checks or starts | the virtual PCs, see [usb/lab/README.md](../usb/lab/README.md) | 15 min or more |

Always before a release when the change touches it, never left to the night: erasing a drive, saved results and settings, the update transaction (`TxFaultMatrixTests`), redaction of names and serial numbers, pairing and the link between PCs.

A change to shared code (`PcMieru.Core` models, the test helpers, the build files), or one whose reach is not clear: tier 3 before the release.

## 3. Once a night, when `main` moved since the last full run

Every test of every project (CI filter, then `Warp`, then `RealMachine`, one after the other), with every test name compared with `--list-tests`. The tests that break something on purpose are ordinary tests or CI steps here (`test-repo-hygiene.ps1`, the negative controls, the fault matrix), so they are part of it. A failure is fixed before the next release.

## Rules

- A new test goes with its tier and its time in the pull request. One that takes more than about 30 seconds gets a line above when it is not in CI.
- A skipped test proves nothing. Look at the count of skipped tests in CI and in the full run, and make a test that CI can run fail there instead of skipping (`PCM_REQUIRE_USB_SIDE` in `ci.yml`).
- No looser threshold and no deleted test to make a run pass. A test that goes needs its reason written down first.
- Heavy runs stay within the CPU share of the PC and do not start while a game or a recording runs.
