# Held combined release, October 17, 2026

Public-build support and typed events have been combined locally. This record
is verification evidence, not a publication or deployment record.

Validated: 110 .NET core tests, 110 Unity EditMode tests, 6 Unity PlayMode tests.

The merge preserves public-key consent and inert-without-key behavior,
stable event IDs, typed event helpers and opt-in performance sampling.
JavaScript now defers performance listeners until consent; Android health
summaries carry the same deduplication IDs as other events.

Physical-device and live-service validation is not implied by these checks.
Publishing, tags, marketplace submission and deployments remain held pending
owner approval. Older README test counts describe their earlier branch runs;
this file records the combined candidate.

## 0.3.1 remote config and experiments

Validated locally: 116 .NET core tests passed (six remote-config regressions),
netstandard2.0 core compile passed with zero warnings/errors, and all runtime
sources including the Unity facade and transport compiled against the installed
Unity 6000.6.5f1 assemblies with zero warnings/errors.

The six tests cover automatic startup, strict getters and defensive copies,
queue-time exposure snapshots, scoped offline cache and exact ETags, consent
purge, identity/reset and overlapping request races, atomic malformed-response
rejection, size/depth/count bounds, authorization refusal and opt-in inactivity.

A new Unity EditMode run was attempted but stopped after Unity's licensing
client initialization timed out; it did not produce a test result. The earlier
110 EditMode / 6 PlayMode results above do not validate this new change. Real
service/device tests and a fresh Unity Test Runner run remain outstanding.
No push, tag, publication or deployment performed.

Config identifier compatibility audit: 7 focused .NET config tests passed; no production validator change was needed.
Config property keys reject constructor/prototype, including nested JSON properties.
Experiment keys and variant labels may use those words as string values, matching
the server contract. Regression coverage distinguishes those cases. Publishing remains held.

Screenshot Player Reports: 119 .NET core tests passed. All Runtime C# sources, including the facade and UnityWebRequest transport, compile against installed Unity 6000.6.5f1 assemblies with C# 7.3, zero warnings/errors. Unity EditMode execution attempted but blocked by local license initialization timeout; this is not an Editor execution pass. No live storage provider or physical-device screenshot run was performed. Existing held 0.3.1 candidate now includes this feature; no tag, push or publication occurred.

## 0.6.0: identify players who sign in (November 19, 2026)

- Branch `feat/identify`, built to the platform's identify contract version 2.
- `Tools/test.sh` (.NET, engine free): **234 passed**, 0 failed (199 before).
  `Tools/compile-check.sh`: Runtime/Core compiles as C# 7.3 for netstandard2.0.
  All Runtime sources, the MonoBehaviour layer included, compile against the
  Unity 6000.6.5f1 engine assemblies.
- Not run in the Unity Editor or its Test Runner, and not on a device. The new
  `.meta` files were written by hand with fresh GUIDs, not by the Editor.
- No live Ravensight service was used. Nothing was published, tagged or deployed.

### Campaign links (same 0.6.0)

- Branch `feat/campaign-link`, on `feat/identify` at a69745a, built to the
  campaign link contract (the JS SDK is the reference).
- `Tools/test.sh` (.NET, engine free): **301 passed**, 0 failed, 64 of them
  campaign link cases (`Tests/Editor/Core/CampaignLinkTests.cs`): the
  `rs_link` parsing table, validation, once per session, kept after a failed
  or token-less answer, opt in, opt out, disabled, no key, a playtest run
  and a joined session.
- `Tools/compile-check.sh`: Runtime/Core compiles as C# 7.3 for
  netstandard2.0, 0 warnings. All Runtime sources compile against the Unity
  6000.6.5f1 Editor engine assemblies, and again against its WebGL player
  assemblies with `UNITY_WEBGL` defined, so the jslib import compiles; 0
  warnings either way.
- `Plugins/WebGL/RavensightLandingSearch.jslib` was loaded on a host with
  stand-ins for the Emscripten helpers and returned `location.search`
  unchanged (the `#` part excluded), and an empty string with no `window` or
  a throwing `location`. It has not run in a WebGL player or a browser.
- Not run in the Unity Editor or its Test Runner, and not on a device. The new
  `.meta` files were written by hand with fresh GUIDs, not by the Editor.

### Release (November 21, 2026)

- Identify and campaign links together on main at 3d22245.
- `Tools/compile-check.sh`: Runtime/Core compiles as C# 7.3 for
  netstandard2.0. `Tools/test.sh`: **301 passed**, 0 failed.
- All Runtime sources, the MonoBehaviour layer and the WebGL import
  included, compile against the Unity 6000.6.5f1 Editor engine assemblies
  (with and without `UNITY_EDITOR`) and against its WebGL player assemblies
  with `UNITY_WEBGL`: 0 errors.
- The seven new `.meta` files carry well formed GUIDs that no other file in
  the package uses.
- Not run in the Unity Editor or its Test Runner, and not on a device. No
  live Ravensight service was used.

## 0.7.0: sampled positions for Level heatmaps (November 29, 2026)

- Branch `feat/r16-heat`, on main at c51a840 (0.6.1), built to the Level
  heatmaps contract, phase 3 (the JS SDK 0.13.0 is the reference, except
  that 1 second is off here, as the server never answers it).
- `Tools/test.sh` (.NET, engine free): **331 passed**, 0 failed (304
  before), 27 of them position sampling cases
  (`Tests/Editor/Core/PositionSamplingTests.cs`): off by default, on from the
  settings and the session answer, a new answer restarts the timer and 0 or
  absent stops it, 1 and every other value is off, the 3,600 cap and its
  reset in a new session, no consent, an opt-out, no key, disabled, tracking
  off on the server, paused and in the background, a null getter, a
  throwing getter and a bad shape (each warns once), stop and dispose, and
  the event name and data exactly.
- `Tools/compile-check.sh`: Runtime/Core compiles as C# 7.3 for
  netstandard2.0, 0 warnings. All Runtime sources, the MonoBehaviour layer
  included, compile against the Unity 6000.6.5f1 engine assemblies with no
  extra define, with `UNITY_EDITOR` and with `UNITY_WEBGL`: 0 errors, 0
  warnings.
- The two new `.meta` files were written by hand with fresh GUIDs that no
  other file in the package uses.
- Not run in the Unity Editor or its Test Runner, and not on a device. The
  `Update` and `OnApplicationPause` wiring has only been compiled. No live
  Ravensight service was used.
