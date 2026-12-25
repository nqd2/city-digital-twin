# City Digital Twin

Unity project that builds 3D road networks and runs vehicle traffic simulations from OpenStreetMap (OSM) data. You give it GPS coordinates and a radius; it fetches OSM XML, generates road and building meshes, bakes a lane graph, and spawns vehicles that follow lanes, turn rules, and traffic lights.

## Upstream Code

This repository bundles two third-party projects inside `UnityProject/` so it opens without external setup:

- [rwth-irt/osm2unity](https://github.com/rwth-irt/osm2unity) (BSD-3-Clause, commit `3133a624`) in `UnityProject/Packages/com.irt.osm2unity/` for OSM-to-road parsing and mesh generation.
- [NgoThao0111/BrainSelector](https://github.com/NgoThao0111/BrainSelector) (`BrainFramework`, commit `f90b73c`) in `UnityProject/Assets/ThirdParty/BrainFramework/` for vehicle AI integration.

Traffic simulation code also adapts concepts from [maajor/OSMTrafficSim](https://github.com/maajor/OSMTrafficSim) (GPL-3.0, commit `8d7fc0ba`). Map data comes from OpenStreetMap contributors under the [ODbL](https://www.openstreetmap.org/copyright).

## Requirements

- Unity `2022.3.62f3` LTS
- Windows, macOS, or Linux (64-bit)
- Packages listed in `UnityProject/Packages/manifest.json`, including:
  - `com.unity.burst` `1.8.18`
  - `com.unity.collections` `2.1.4`
  - `com.unity.entities` `1.0.16`
  - `com.unity.mathematics` `1.2.6`
  - `com.unity.render-pipelines.universal` `14.0.12`
  - `com.unity.ai.navigation` `1.1.6`
  - `com.unity.test-framework` `1.1.33`

## Quick Start

1. Open Unity Hub, click **Add project from disk**, and select `UnityProject/`.
2. Open one of the scenes in `UnityProject/Assets/Project/Scenes/`:
   - `TrafficSimulationDemo.unity`
   - `TrafficBrainDemo.unity`
   - `TrafficBrainBoulevardDemo.unity`
   - `NguyenTrai_200.unity`, `NguyenTrai_500.unity`, `NguyenTrai_1000.unity`, `NguyenTrai_2000.unity`
3. Press **Play**.
   - Move the camera with `WASD` and hold the right mouse button to look around.
   - Press `H` to toggle the traffic HUD.

## Generate a New Map

1. Open `OSM2Unity > Road Geometry Generator` in the Unity menu bar.
2. Pick a Hanoi preset or enter latitude, longitude, and radius in meters.
3. Choose a road width profile (`VietnamUrbanRealistic` or `StrictOsm`), scale (`0.8x` to `1.5x`), and ground imagery source (`EsriWorldImagery`, `OsmStandardRaster`, or `ProceduralOnly`). None require an API key.
4. Click **Fetch & Generate**.
5. Check **Bake NavMesh** and **Setup Traffic Simulation**, then press **Play**.

## Repository Layout

```
.
├── UnityProject/
│   ├── Assets/
│   │   ├── Project/
│   │   │   ├── Editor/            # Road/building generators, editor window, scene setup
│   │   │   ├── Hanoi/             # Lighting, materials, shaders, satellite textures
│   │   │   ├── Runtime/
│   │   │   │   ├── MapData/       # OSM parser, coordinate transform, road network data
│   │   │   │   ├── Navigation/    # NavMesh helpers
│   │   │   │   ├── Traffic/       # Adapters, rendering, HUD, camera viewer
│   │   │   │   ├── TrafficBrainAdapter/
│   │   │   │   └── TrafficFramework/
│   │   │   ├── Scenes/            # Demo and Nguyen Trai density scenes
│   │   │   └── Tests/             # 15 EditMode and 3 PlayMode test files
│   │   ├── ThirdParty/
│   │   │   └── BrainFramework/    # Vendored BrainSelector code
│   │   └── NgaTuSo500.unity
│   ├── Packages/
│   │   ├── com.irt.osm2unity/     # Vendored osm2unity package
│   │   └── manifest.json
│   └── ProjectSettings/
├── TestData/
│   ├── OSM/                       # Real Hanoi OSM extracts (Hoan Kiem, Nguyen Trai)
│   └── Synthetic/                 # Small XML fixtures (oneway, turns, grade separation)
└── scripts/
    ├── clip-nguyen-trai.py        # Crops OSM data for Nguyen Trai test areas
    └── run-tests.ps1              # Runs Unity EditMode/PlayMode tests in batch mode
```

## Run Tests

Use PowerShell to run Unity tests without opening the Editor UI:

```powershell
# Run EditMode and PlayMode
.\scripts\run-tests.ps1 -TestPlatform Both

# Run only EditMode
.\scripts\run-tests.ps1 -TestPlatform EditMode

# Run only PlayMode
.\scripts\run-tests.ps1 -TestPlatform PlayMode
```

Test fixtures cover one-way roads (`oneway=yes`, `oneway=-1`), multi-lane splits, turn restrictions, four-way intersections, and vertical separation for overpasses and tunnels.

## Notes on Large Files

Two tracked files exceed GitHub's 50 MB advisory threshold (both stay under the 100 MB limit):

- `UnityProject/Assets/NgaTuSo500.unity` (78.4 MB)
- `UnityProject/Packages/com.irt.osm2unity/Editor/Resources/dgm200_utm32s.txt` (83.9 MB)

Unity build caches, `TestResults/`, `*.log`, and presentation slides (`*.pptx`) stay ignored in `.gitignore`.
