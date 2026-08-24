# Math Classroom

A multiplayer **mixed-reality** math classroom for Meta Quest. Students and a teacher share a room where they draw 3D shapes in the air with their controllers and plot 3D function surfaces together, with live voice chat — and the drawings hang in the users' **real** room, composited into their actual surroundings via Quest passthrough.

> 📸 *Screenshot/GIF placeholder — drop in a passthrough shot of a plotted surface and a colocated session here.*

## Overview

A room owner (the teacher) hosts a session and students join with a room code. Everyone sees the same 3D drawings and function graphs floating in space, hears each other over voice chat, and can grab, move, and resize what's been drawn. When two people are physically in the same room, the app can align their headsets to a shared real-world anchor so they see the exact same curve hanging in the exact same spot on the wall, and see each other's hands where their real hands actually are.

The XR side is entirely hand-rolled — there's no XR Interaction Toolkit anywhere in this project. The controller input reading, hand poses, grabbing, and rig all predate the Meta XR SDK integration, which is part of what made adding passthrough and spatial anchors later a drop-in rather than a re-platform.

## Technical highlights

- **Hand-rolled XR input and rig** — controllers are read directly through `UnityEngine.XR.InputDevices`, with a full keyboard fallback so the entire app is playable in the Editor without a headset.
- **Dual-copy networked drawing** — every stroke exists as a zero-latency local copy plus a networked twin, paired positionally through a queue rather than by ID, so authoring never waits on a round trip.
- **Shared-anchor colocation** — the virtual world never moves; only a colocated player's rig re-aligns to a shared `OVRSpatialAnchor`, every frame, so an existing anchor's ongoing refinement never lets a naive one-shot alignment silently drift out of agreement.
- **A hand-written expression evaluator** — a recursive-descent parser (no external math library) drives live 3D surface and vector-field rendering, including a `±√` token that renders a function as a genuine two-sheet surface instead of a single height value.
- **Custom Shader Graph shading** — height-gradient surface coloring plus a hand-written HLSL node that lights up the exact intersection curve where a movable cutting plane slices through a graphed surface, computed per-pixel in world space.

## Tech stack

| | |
|---|---|
| Engine | Unity 6000.5.4f1, Universal Render Pipeline 17.5 |
| Platform | Android / Meta Quest, ARM64-only, IL2CPP |
| XR | Meta XR Core SDK 205.0.0 + Oculus XR Plugin 4.5.4 (passthrough, spatial anchors) — no XR Interaction Toolkit |
| Networking | Netcode for GameObjects 2.13.0 over Unity Relay (host/client, DTLS) |
| Voice | Vivox 16.10.0 |
| Devices | Quest 2 / Pro / 3 / 3S |

## Architecture

### Session & room flow
A lobby scene assigns each client a role: an empty room code allocates a Relay session and makes that client the room owner (teacher); a non-empty code joins an existing one as a student. Vivox joins a matching voice channel automatically. Room-owner status gates the teacher-only tools — seat assignment, placing the shared anchor, clearing the room.

### Mixed reality / passthrough
Passthrough on Quest is a compositor layer the Meta runtime draws underneath the app, not a render feature — the app just needs a genuinely transparent background (solid-color clear, alpha 0, no skybox, HDR off) and the OS composites the real camera feed behind it. Passthrough state also drives boundaryless mode: with the Guardian grid hidden, passthrough itself becomes the only thing warning a student about a real wall, so the two are deliberately tied together.

### Colocation (shared spatial anchors)
Two headsets physically in the same room can share a spatial anchor so they see the same drawing hanging in the same real spot. The key design choice: the shared virtual world never moves — every stroke is baked into a world-space mesh once — so aligning a player to the anchor just repositions that one player's rig, leaving every networked transform and collider untouched. Alignment is re-derived every frame rather than snapshotted once, because the OS keeps refining anchor tracking after localization; a one-shot alignment would drift out of agreement within minutes.

### Drawing replication
Every stroke exists twice: a local copy the author draws against with zero network latency, and a networked twin everyone else sees, spawned by the server and paired to the local copy positionally through a queue. Late joiners are caught up by replaying each drawing's *definition* — vertex points for a freehand stroke, a function string and bounds for a graph — rather than syncing a live mesh.

### Graphing & vector fields
A hand-written recursive-descent expression parser evaluates user-typed functions of `x`, `y`, and `z`, driving both a live 3D surface grapher and a 3D vector field renderer. A function that starts with a `±√` token is read as a radicand and rendered as a two-sheet surface — both signs of the square root in one mesh — rather than a single height value.

### Shading
The graphed surface uses a custom Shader Graph material for height-gradient coloring, lit by a runtime-generated environment reflection and a head-mounted point light. A hand-written HLSL Custom Function node lets up to four movable cutting planes light up the exact curve where they intersect a graphed surface, computed per-pixel in world space.

## Project structure

```
Assets/Scripts/   41 C# files — all gameplay/networking/XR code
Assets/Editor/    3 editor tools — Meta SDK project-settings automation, menu-prefab patchers
Tools/            MetaSdkPatch - required patch for the Meta XR SDK to compile on this Unity version
docs/             Dated, per-feature design documents written during development
```

## Running it yourself

Requires Unity **6000.5.4f1** exactly, and either a Quest 2/Pro/3/3S or just the Editor — a full keyboard fallback makes the app playable in Play mode with no headset attached (multiplayer testing still needs two running clients). See `CLAUDE.md`'s **Build and test** section for the one-time setup steps that must be run before the project will open, compile, or build (a required Meta SDK patch, an Input Handling setting that must stay on its non-default value, and the build scene order).

## Development process

`docs/` holds dated design documents written for each major piece of work — colocation, the 3D vector field system, the surface-shading pass — each citing real files, line numbers, and what was actually tested versus what still needs a headset. `CLAUDE.md` at the repo root is the living architecture reference.

This project was built with heavy AI-pair-programming assistance (Claude Code), with `CLAUDE.md` doubling as the onboarding document that made that workflow effective — a snapshot of the project's real structure and its sharper edges, kept current as the code changed.

## Known limitations

- Several recent features (3D vector fields, the menu-spawn placement fix, plane-cut surface shading) compile cleanly but their in-headset test plans haven't been run yet — tracked candidly in `docs/` rather than glossed over.
- Vector field bounds are hardcoded to ±5, with no density control or magnitude-based coloring yet.
- A working "back to VR" passthrough toggle exists in code but isn't wired into either menu prefab yet, so the app is currently passthrough-only.
- No automated test suite — the project has no CI and no test assemblies; everything is verified by hand in the Editor or on-device.

## License

MIT — see [`LICENSE`](./LICENSE). `Assets/Oculus/` and `Assets/TextMesh Pro/` are vendored third-party assets distributed under their own respective terms, not this repository's license grant.

## Contact

[github.com/eastridges](https://github.com/eastridges)
