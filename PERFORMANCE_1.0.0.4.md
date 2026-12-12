# Glamour Saver 1.0.0.4 performance checks

The comparison uses the 1.0.0.3 display and message algorithms and the new Release assembly. Run `dotnet build PerformanceSmoke -c Release` from the repository root, then set `$env:DOTNET_TieredCompilation='0'` in a test shell and run `dotnet PerformanceSmoke/bin/Release/net10.0-windows/PerformanceSmoke.dll`. The development environment needs the Dalamud API 15 libraries used to build the plugin.

The following measurements used .NET SDK 10.0.401 on Windows x64 with tiered compilation disabled. Each entry is the median of seven alternating runs after warmup. The allocation count is per operation on the measuring thread. The test supplies synthetic AgentInspect data and invokes the new methods via pre-bound delegates. The old code models the corresponding operations, including a separate readiness probe. The preview measurement covers equipment scanning and unchanged localized detection text at 420 × 600. It excludes window lookups, native rendering, and other controls.

| Operation | Iterations/run | ns before → after | bytes before → after |
| --- | ---: | ---: | ---: |
| Select 13 appearance IDs | 300,000 | 20.5 → 15.9 | 0 → 0 |
| Ready, first slot occupied | 500,000 | 9.9 → 2.0 | 0 → 0 |
| Settings with position preview | 50,000 | 140.9 → 12.8 | 376 → 0 |
| Prepare 13 Japanese Markdown rows with slots and links | 10,000 | 1344.9 → 503.7 | 7168 → 3368 |
| Waiting, all slots empty | 300,000 | 9.4 → 9.9 | 0 → 0 |

Small nanosecond differences varied with the JIT. In the same run with default tiering the five pairs were 16.3 → 9.4, 9.4 → 11.4, 202.5 → 30.8, 1675.2 → 766.4 and 10.4 → 9.4 ns. Neither single readiness timing is a reliable estimate of the frame rate. The stable gains were in preview text, appearance collection and Discord formatting. The waiting path now queries the agent once per draw, including when the Settings diagnostic is visible. With the settings diagnostic hidden, position preview needs no equipment query. A click still revalidates the window when editing and obtains fresh equipment when posting.

The test compares all 8192 occupancy masks, appearance priority, slot order, seven UI languages, localized status and dimension changes, and Markdown with and without slots, including escaping and Unicode. The plugin has no local catalogue or filter UI. The search links retain the existing host mapping and escaped item names. No additional network or persistence work was introduced.

The Release rebuild had zero warnings and errors. The 40 persistence checks and localization, migration, canonical tab and PNG smoke tests passed. SHA-256 checks covered all six files under the shared templates and the local Shared folder together. The shared tab call, support section and language selector matched the published source. The package has ten expected entries. No live FFXIV, Discord, user settings, FPS or GPU measurements were involved. This update does not address the separate 1.0.0.2 review findings.
