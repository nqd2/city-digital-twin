# OPENSTREETMAP DATA CHARACTERISTICS, LIMITATIONS & RECOVERY SPECIFICATION

**Document Version:** 1.0.0  
**Status:** Approved  
**Author:** Agent B (`mapdata`)  
**Applicable Milestones:** M2 (F-01, F-03, F-04), M6 (M6-05, T-03, T-08, T-12, T-14)  
**Target Audience:** Engine developers, technical directors, simulation engineers, and QA teams.

---

## 1. Executive Summary & Purpose

OpenStreetMap (OSM) is a collaborative, open-access, crowd-sourced geographic database. While it offers unparalleled global coverage, its crowd-sourced nature introduces significant data heterogeneity:
- Critical simulation attributes (lane counts, road widths, turn restrictions, speed limits) are often unmapped or inconsistently formatted.
- Geometric 2D projections do not naturally encode 3D vertical clearance (bridges, tunnels, overpasses).
- Spatial boundary queries inevitably clip roads crossing the search circumference.

This document serves as the authoritative technical reference detailing:
1. **Known tag coverage gaps and ambiguities** in raw OSM datasets.
2. **The fallback profile rules matrix** and **source confidence provenance tracking** (F-03).
3. **Overpass API spatial acquisition, clipping, and buffer margin policies** (F-01).
4. **Vertical grade separation and layer isolation rules** (T-12).
5. **The Quality Diagnostics framework** implemented via `RoadNetworkValidator` (M2-05).
6. **Fault resilience, offline caching, and recovery protocols** (M6-05).
7. **Legal attribution requirements** under the Open Database License (ODbL).

---

## 2. OpenStreetMap Tag Coverage Gaps & Ambiguities

### 2.1 The Semantic Gap: Visual Map vs Simulation Graph
In standard GIS visualization, drawing a polyline with a label is sufficient. For microscopic vehicular traffic simulation, however, the simulation engine requires a **directed, topologically closed, lane-level mathematical graph**. Raw OSM data frequently lacks the required metadata.

```
+---------------------------+-----------------------------+-----------------------------+
| Road Characteristic       | OSM Mapping Frequency       | Impact on Traffic Simulation|
+---------------------------+-----------------------------+-----------------------------+
| Highway Classification    | ~99.9% (Almost universal)   | Primary classification base |
| One-Way Directionality    | ~85% urban, ~50% rural      | Risk of head-on collisions  |
| Explicit Lane Count       | ~25% - 40% globally         | Lateral road capacity error |
| Explicit Road Width       | < 5% of all roads           | Mesh & collision sizing err |
| Turn Lane Channelization  | < 10% (intersections only)  | Junction turning conflicts  |
| Turn Restriction Relation | < 15% (dense cities only)   | Illegal turning maneuvers   |
| Explicit Speed Limit      | ~30% - 60% (varies by state)| Vehicle cruising speed err  |
| Grade Separation (Layer)  | ~80% of bridges/tunnels     | False grade-level crossing  |
+---------------------------+-----------------------------+-----------------------------+
```

### 2.2 Detailed Coverage Analysis

#### 1. Lane Counts (`lanes`, `lanes:forward`, `lanes:backward`)
- **Urban Arterials:** Major roads (`motorway`, `trunk`, `primary`) usually possess the `lanes=*` tag, but secondary and residential streets overwhelmingly omit it.
- **Directional Asymmetry:** Most roads only carry a single scalar `lanes=3`. Raw OSM rarely specifies whether this represents $2+1$ (e.g. climbing lane) or an alternating reversible lane.
- **Heuristic Implication:** The parser must calculate directional distribution based on one-way status and road class defaults.

#### 2. Physical Width (`width`, `width:lanes`)
- The `width` tag is absent in over $95\%$ of global road ways.
- When present, string values exhibit format diversity: `"7.0"`, `"7m"`, `"7.50 m"`, `"24ft"`.
- If an engine renders meshes with hardcoded widths without checking functional class, residential roads become unrealistically wide highways, or motorways become impassably narrow.

#### 3. Turn Channelization (`turn:lanes`, `turn:lanes:forward/backward`)
- Standard OSM tags declare turning arrows painted on the road surface using pipe-delimited tokens: `turn:lanes = left|through;right`.
- In suburban and rural areas, this tag is almost entirely absent. Without it, standard navigation graphs cannot determine which lane is legally entitled to make a left turn at a multi-lane approach.

#### 4. Restriction Relations (`type=restriction`)
- In OSM, turn prohibitions (`no_left_turn`, `no_u_turn`, `only_straight_on`) are modeled as separate XML `<relation>` elements linking a `from` way, a `via` node, and a `to` way.
- Many mappers neglect relation modeling or map only physical barriers.
- Furthermore, naive parsers (such as upstream OSM2Unity) drop all relation elements entirely, resulting in vehicles making illegal turns (e.g., across divided multi-lane highways).

#### 5. Speed Limits (`maxspeed`)
- Speed limits often depend on statutory regional rules rather than signposted tags (e.g., German *StVO* urban limit of $50\text{ km/h}$, residential *Spielstraße* of $10\text{ km/h}$).
- Raw strings can include country prefixes (`DE:urban`, `FR:rural`) or non-metric units (`30 mph`).

---

## 3. Fallback Profile Architecture & Source Confidence (F-03)

To ensure simulation reliability while maintaining complete transparency regarding data provenance, every road attribute is stamped with a `SourceConfidence` enum.

```csharp
public enum SourceConfidence : byte
{
    Explicit = 0,    // Directly parsed from OSM XML tag (100% verified)
    Inferred = 1,    // Heuristically derived from functional road class profile
    Overridden = 2   // Explicitly overridden by user configuration / inspector
}
```

### 3.1 Functional Road Class Fallback Matrix

When tags are absent, `OsmToRoadNetworkParser` applies the following standardized, regionally calibrated fallback matrix (Acceptance Test `T-08`):

| RoadClass (`highway=*`) | Default Total Lanes | Two-Way Distribution (Fwd / Bwd) | Default Lane Width ($m$) | Default Speed ($m/s$ / $km/h$) | Default Layer |
|---|---|---|---|---|---|
| **Motorway** | 2 | 2 / 0 (Implicit Forward) | 3.75 m | 33.3 m/s (120 km/h) | 0 |
| **MotorwayLink** | 1 | 1 / 0 (Implicit Forward) | 3.75 m | 16.7 m/s (60 km/h) | 0 |
| **Trunk** | 2 | 1 / 1 | 3.50 m | 27.8 m/s (100 km/h) | 0 |
| **TrunkLink** | 1 | 1 / 0 (Implicit Forward) | 3.50 m | 13.9 m/s (50 km/h) | 0 |
| **Primary** | 2 | 1 / 1 | 3.50 m | 22.2 m/s (80 km/h) | 0 |
| **PrimaryLink** | 1 | 1 / 0 (Implicit Forward) | 3.50 m | 11.1 m/s (40 km/h) | 0 |
| **Secondary** | 2 | 1 / 1 | 3.25 m | 16.7 m/s (60 km/h) | 0 |
| **SecondaryLink** | 1 | 1 / 0 (Implicit Forward) | 3.25 m | 11.1 m/s (40 km/h) | 0 |
| **Tertiary** | 2 | 1 / 1 | 3.00 m | 13.9 m/s (50 km/h) | 0 |
| **TertiaryLink** | 1 | 1 / 0 (Implicit Forward) | 3.00 m | 8.3 m/s (30 km/h) | 0 |
| **Residential** | 2 | 1 / 1 | 2.75 m | 8.3 m/s (30 km/h) | 0 |
| **Unclassified** | 2 | 1 / 1 | 3.00 m | 8.3 m/s (30 km/h) | 0 |
| **LivingStreet** | 1 | 1 / 1 (Yield-shared) | 2.50 m | 4.2 m/s (15 km/h) | 0 |
| **Service** | 1 | 1 / 1 (Yield-shared) | 2.50 m | 4.2 m/s (15 km/h) | 0 |
| **Pedestrian** | 1 | Non-drivable | 2.00 m | 1.4 m/s (5 km/h) | 0 |
| **Track** | 1 | Non-drivable | 2.50 m | 4.2 m/s (15 km/h) | 0 |

### 3.2 Oneway Resolution Policy

```
[OSM Way Parsed]
       |
       v
Is junction=roundabout? ------------[YES]------------> OnewayType.Forward (Explicit)
       |
      [NO]
       v
Has oneway=* tag?
       |---[oneway=yes | 1 | true]-------------------> OnewayType.Forward (Explicit)
       |---[oneway=-1 | reverse]---------------------> OnewayType.Backward (Explicit, Inverted Polyline)
       |---[oneway=no | 0 | false]-------------------> OnewayType.TwoWay (Explicit)
       |---[oneway=reversible]-----------------------> OnewayType.Reversible (Explicit)
       |
      [NO]
       v
Is highway=motorway | motorway_link? --[YES]---------> OnewayType.Forward (Inferred)
       |
      [NO]
       v
Default Road Classification -------------------------> OnewayType.TwoWay (Inferred)
```

> [!IMPORTANT]
> **Centerline Inversion Invariant (`oneway=-1` — T-05):**
> When a road is tagged `oneway=-1`, vehicles travel strictly against the node sequence stored in the OSM way. The parser sets `TravelDirection = -1` and reverses the generated lane centerline array. Vehicle agents therefore advance from entrance ($index\ 0$) to exit ($index\ last$) along the true direction of legal traffic.

---

## 4. Overpass API Spatial Acquisition, Clipping & Buffer Policies (F-01)

### 4.1 The Circumference Clipping Problem
When querying the Overpass API using a geographic bounding circle `(around:radius, lat, lon)`, the Overpass server returns:
- Nodes falling strictly inside the circle.
- Ways that have at least one node inside the circle.

**Failure Mode:** If a multi-kilometer arterial road traverses the perimeter, Overpass includes the portion inside the circle but cuts off the external nodes unless recursive recurse-down `(._; >;);` and recurse-up queries are carefully formulated. Without an adequate buffer margin, vehicles reaching the perimeter encounter an abrupt geometric dead-end inside the user's active viewport.

```
       Query Perimeter (Radius R)
               |
        +------+------+
       /       |       \
      /   +----+----+   \
     |   /     |     \   |
     |  |  Simulation |  | <--- Truncated Way ends abruptly inside active area!
     |  |  Viewport   |  |
     |   \     |     /   |
      \   +----+----+   /
       \       |       /
        +------+------+
               ^
               |
      Expanded Buffer Zone (+20%)
```

### 4.2 Buffer Policy Specification
To guarantee topological continuity across the simulation boundary:
$$\text{QueryRadius} = \max\left(R_{\text{requested}} \times 1.20, R_{\text{requested}} + 150.0\text{ meters}\right)$$

1. **Expanded Download:** The client requests data with the $+20\%$ buffer margin.
2. **Topological Completeness:** Any way entering the outer perimeter retains its connecting nodes and junction topology well outside the visible camera frustum.
3. **Boundary Dead-End Suppression:** Vehicle agents are only spawned within the primary requested radius $R_{\text{requested}}$, ensuring that agents have ample distance to travel before reaching the outer edge of the network.

---

## 5. Vertical Grade Separation & Layer Filtering (T-12)

A common bug in procedural GIS importers is creating spurious flat intersections where an elevated flyover, bridge, or tunnel crosses directly above or below a surface street.

### 5.1 Invariant Rules
1. **Vertical Layer Quantization:** Every road segment is assigned a discrete signed integer `Layer` in range $[-5, +5]$ (OSM `layer=*` tag, defaulting to $0$).
2. **Elevation Tag Inference:**
   - `bridge=yes` $\implies Layer = \max(1, Layer)$.
   - `tunnel=yes` $\implies Layer = \min(-1, Layer)$.
3. **Junction Keying Invariant:** Junctions are uniquely identified and grouped by the composite tuple:
   $$\text{JunctionKey} = (\text{OsmNodeId}, \text{Layer})$$
4. **Cross-Layer Connectivity Ban:** Segments with differing layers ($Layer_A \neq Layer_B$) **NEVER** share a junction, **NEVER** generate connecting turn curves, and **NEVER** exchange vehicle agents.

### 5.2 Geometric 2D Crossing Fallback
In rare instances, OSM mappers mistakenly share a single XML `<node>` between a bridge (`layer=1`) and a ground road (`layer=0`). The parser detects this condition:
- Because the registry groups ways by `(nodeId, layer)`, the ground road registers under `(nodeId, 0)` while the bridge registers under `(nodeId, 1)`.
- Each layer forms an independent topological endpoint.
- Zero cross-layer turn connections are synthesized, strictly fulfilling Acceptance Test `T-12`.

---

## 6. Quality Diagnostics Framework (M2-05)

To prevent corrupted or ill-conditioned geometry from crashing procedural mesh builders or Burst-compiled ECS jobs, the `RoadNetworkValidator` class performs automated structural verification.

### 6.1 Validation Rules & Severity Levels

| Severity | Target Element | Integrity Rule Description |
|---|---|---|
| **ERROR** | `CanonicalRoadSegment` | Segment contains fewer than 2 polyline vertices. |
| **ERROR** | `CanonicalRoadSegment` | Polyline vertex contains `NaN` or `Infinity`. |
| **ERROR** | `CanonicalRoadSegment` | `TotalWidth <= 0.0`. |
| **ERROR** | `CanonicalRoadSegment` | Inconsistent lane count: $Total \neq Forward + Backward$. |
| **ERROR** | `CanonicalRoadSegment` | Duplicate `SegmentId` detected. |
| **ERROR** | `CanonicalLane` | Lane contains fewer than 2 centerline points. |
| **ERROR** | `CanonicalLane` | Duplicate `LaneId` detected. |
| **ERROR** | `CanonicalLane` | `ParentSegmentId` does not exist in segment dictionary. |
| **ERROR** | `CanonicalLane` | `SuccessorLaneId` does not exist in lane dictionary. |
| **ERROR** | `CanonicalJunction` | Connected segment layer does not match junction layer. |
| **ERROR** | `LaneTurnConnection` | `FromLaneId` or `ToLaneId` does not exist. |
| **WARNING** | `CanonicalRoadSegment` | Segment length is near zero ($< 0.001\text{m}$). |
| **WARNING** | `CanonicalLane` | Lane length is near zero ($< 0.001\text{m}$). |
| **WARNING** | `CanonicalJunction` | Junction connects fewer than 2 segments (isolated dead-end). |
| **WARNING** | `TurnRestriction` | `FromWayId` or `ToWayId` not found in parsed segments. |

### 6.2 Diagnostic Summary Output Example
```
=== RoadNetworkData Quality Diagnostics Report ===
Status: VALID (PASSED)
Elements: 4 segments, 8 lanes, 1 junctions, 1 restrictions
Issues: 0 errors, 0 warnings, 0 infos
Provenance Summary:
  Lanes: 4 explicit, 0 inferred
  Widths: 1 explicit, 3 inferred
  Speeds: 4 explicit, 0 inferred
```

---

## 7. Offline Playback, Fault Resilience & Recovery Protocols (M6-05)

Robust simulation pipelines must survive unstable network connections, rate limits, corrupted XML, and repeated generation without leaking memory or corrupting open scenes.

```
+-----------------------------------------------------------------------------------------+
|                                FAULT RECOVERY MATRIX                                    |
+--------------------------+-----------------------+--------------------------------------+
| Error Condition          | Immediate Handling    | Recovery Protocol                    |
+--------------------------+-----------------------+--------------------------------------+
| Invalid GPS Input        | Parameter validation  | Reject with ArgumentOutOfRangeException; |
| (lat > 90, radius <= 0)  | in GeoAreaRequest     | keep existing scene completely intact|
+--------------------------+-----------------------+--------------------------------------+
| Network Disconnected     | Check LocalOsmCache   | Load cached XML matching request     |
| (Offline Mode)           | on disk via SHA-256   | hash; generate identical map scene   |
+--------------------------+-----------------------+--------------------------------------+
| HTTP 429 Too Many Req /  | OverpassClient retry  | Rotate across 3 mirror endpoints;    |
| HTTP 504 Gateway Timeout | with exponential wait | exponential backoff (1s, 2s, 4s)     |
+--------------------------+-----------------------+--------------------------------------+
| Network Complete Failure | Cache fallback check  | Fallback to existing stale cache;    |
| (All mirrors fail)       |                       | if missing, show error dialog safely |
+--------------------------+-----------------------+--------------------------------------+
| Corrupt / Malformed XML  | XmlDocument.LoadXml   | Catch XmlException; display error;   |
| (Truncated file)         | try-catch block       | abort import without touching scene  |
+--------------------------+-----------------------+--------------------------------------+
| Empty Geographic Region  | Count highway ways    | Display warning "No drivable roads   |
| (Ocean / Desert)         | after XML parse       | found in area"; abort cleanly        |
+--------------------------+-----------------------+--------------------------------------+
| Repeated Regeneration    | Safe destruction &    | Destroy old GameObjects/colliders;   |
| (10 consecutive cycles)  | unmanaged Blob dispose| call _graphBlob.Dispose(); 0 leaks   |
+--------------------------+-----------------------+--------------------------------------+
```

### 7.1 Local Caching Architecture
- Cache storage directory: `UnityProject/Assets/Project/Cache/OSM/` (in Editor) or `Application.persistentDataPath/OSMCache/` (in standalone player builds).
- Deterministic hash key:
  $$\text{Key} = \text{SHA256}(\text{lat:F6}, \text{lon:F6}, \text{radius:F0}, \text{includeBuildings})$$
- Paired file storage:
  - `<hash>.osm`: Raw XML byte stream directly from Overpass.
  - `<hash>.meta.json`: Query timestamp, geodetic coordinates, element counts, file size.

### 7.2 Unmanaged Memory Lifecycle (T-16)
When repeatedly generating or resetting simulation maps in the Editor or PlayMode:
- All unmanaged ECS BlobAssets (`BlobAssetReference<TrafficGraphBlob>`) are explicitly disposed via `_graphBlob.Dispose()`.
- All previously generated GameObjects under the generated root are destroyed via `Object.DestroyImmediate()`.
- Verified by PlayMode test `T16_Regeneration_TenCycles_ZeroBlobLeak`: 10 consecutive generate/clear cycles produce **0 leaked BlobAssets** and **0 orphaned ECS entities**.

---

## 8. Licensing, Legal Attribution & Fair Use

OpenStreetMap data is licensed under the **Open Database License (ODbL)** by the OpenStreetMap Foundation (OSMF). Any software consuming or visualizing OSM data must strictly adhere to attribution guidelines.

### 8.1 Required Attribution String
Every display surface (Editor Window, Scene UI, HUD, README, exported screenshots) must include the attribution notice:
$$\text{"© OpenStreetMap contributors"}$$

### 8.2 Embedded Provenance Notice
In `RoadNetworkData`, every generated map file embeds the licensing notice directly in `MapMetadata`:
```csharp
public string AttributionNotice = "© OpenStreetMap contributors (ODbL)";
```
This notice is automatically displayed in the `RoadNetworkEditorWindow` inspector and logged during procedural map generation.
