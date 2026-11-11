# CANONICAL MAP DATA MODEL & OVERPASS ACQUISITION SPECIFICATION

**Document Version:** 1.0.0  
**Status:** Approved Specification  
**Author:** Agent B (`mapdata`)  
**Target Platform:** Unity 6000.3.x / Unity 2022.3 LTS  
**Applicable Milestones:** M0, M2 (F-01, F-03, F-04), downstream M3 (F-02), M4 (F-05, F-06), M5 (F-07)

---

## 1. Executive Summary & Architectural Role

In this project, OpenStreetMap (OSM) serves as the singular real-world geospatial source. However, downstream consumers have fundamentally different needs:
1. **Procedural Road Mesh Rendering (OSM2Unity / RoadMaker / Intersection):** Requires 3D polygonal cross-sections, continuous boundary polylines, terrain conformal elevation, lane line markings (`LineRenderer`), and intersection cap meshes.
2. **Microscopic Vehicle Simulation (OSMTrafficSim / ECS):** Requires a mathematical, directed lane-level topology graph (`RoadSegment`, `RoadNode`, legal successor links, turn restrictions, traffic signal states, speed limits, lane centerlines).
3. **Unity AI Navigation (NavMesh):** Requires driveable surface polygon colliders baked into a `NavMeshSurface` for pedestrian/auxiliary pathing.

```
+-----------------------------------------------------------------------------------+
|                            OpenStreetMap Data Source                              |
|           (Overpass API Live Query / Local Cached .osm XML / GeoJSON)             |
+-----------------------------------------------------------------------------------+
                                          |
                                          v [M2-01]
+-----------------------------------------------------------------------------------+
|                     Acquisition & Caching Engine (F-01)                           |
|       - OverpassClient (Resilient HTTP, exponential backoff, rate limit retry)    |
|       - LocalOsmCache (SHA256 request hashing, offline persistence, metadata)     |
+-----------------------------------------------------------------------------------+
                                          |
                                          v [M2-02, M2-03]
+-----------------------------------------------------------------------------------+
|                         OSM Normalized Parser & Transform                         |
|       - High-precision Geodesic/Mercator Projection (Double precision offset)     |
|       - Rich Tag Parsing (oneway=-1/yes/no, lanes:fwd/bwd, turn:lanes, layer)     |
|       - Relation Parser (Restriction: no_left_turn, only_straight_on, etc.)       |
+-----------------------------------------------------------------------------------+
                                          |
                                          v [M2-04]
+===================================================================================+
|               CANONICAL DATA CONTRACT: RoadNetworkData (F-04)                     |
|  - GeoAreaRequest & MapMetadata (Origin, Projection, BoundingBox, DataHash)       |
|  - CanonicalRoadSegment (StableId, WayId, RoadClass, Width, Speed, Layer, Nodes)  |
|  - CanonicalLane (LaneId, SegmentId, Direction, Centerline, TurnMask, Successors) |
|  - CanonicalJunction (JunctionId, NodeId, LegalConnections, TrafficControl, Layer)|
|  - TurnRestriction (RelationId, Type, FromWay, ViaNode, ToWay, IsBanned)          |
|  - SourceConfidence (Explicit / Inferred / Overridden)                            |
+===================================================================================+
        |                                   |                                |
        v [M3: Agent C]                     v [M4: Agent D]                  v [M5: Agent E]
+----------------------+          +----------------------+         +----------------------+
|  OSM2Unity Adapter   |          |  TrafficSim Baker    |         |   NavMesh Bridge     |
|  (Procedural Mesh)   |          |  (ECS Lane Graph)    |         |  (NavMeshSurface)    |
+----------------------+          +----------------------+         +----------------------+
```

### Upstream Mismatch Findings (Root Cause Analysis)
Auditing both upstream codebases revealed three critical architectural flaws that would cause severe bugs if unaddressed:
- **Projection Discrepancy:** OSM2Unity (`MercatorProjection.cs`) implements Ellipsoidal Mercator (EPSG:3395 with eccentricity $e \approx 0.0818$), whereas OSMTrafficSim (`Conversion.cs`) implements Spherical Web Mercator (EPSG:3857). This mismatch causes multi-kilometer coordinate offsets and non-uniform scale distortion.
- **Float Precision Loss:** OSM2Unity's `OsmNode` converts degrees to global Mercator meters and casts them immediately to `float` ($X, Y \approx 10^7$ meters). At 7,000,000 meters, IEEE 754 single-precision float has an epsilon (ULP) of 0.5 to 1.0 meter, causing quantization noise and vertex jitter.
- **Tag Oversimplification:** OSM2Unity's `OsmWay` ignores `oneway=-1`, `lanes:forward/backward`, `turn:lanes`, `maxspeed`, `layer`, `bridge`, and `tunnel`, while its `OsmRelation` only parses building outlines and completely drops traffic turn restrictions.

The `RoadNetworkData` specification permanently resolves all three issues.

---

## 2. Coordinate Transformation Specification

### 2.1 Coordinate Reference Systems (CRS)

To guarantee exact co-registration between visual meshes and the ECS simulation graph, a single projection engine (`CoordinateTransform`) is established.

| Parameter | Specification |
|---|---|
| **Input Geodetic Datum** | WGS84 (EPSG:4326), Latitude $[-90.0, +90.0]^\circ$, Longitude $[-180.0, +180.0]^\circ$ |
| **Projected Coordinate System** | Scaled Web Mercator (EPSG:3857) conformal to local ground meters at origin |
| **Unity Local Coordinate System** | Left-Handed Cartesian System: $+X = \text{East}$, $+Y = \text{Up (Elevation)}$, $+Z = \text{North}$ |
| **Local Unit of Measure** | Exactly $1.0\text{ Unity Unit} = 1.0\text{ Local Ground Meter}$ |
| **Reference Origin ($\text{Anchor}$)** | Explicit $(\text{OriginLat}, \text{OriginLon})$ from `GeoAreaRequest` or bounding box centroid |

### 2.2 Scale Factor Correction ($k$)
Standard Web Mercator (EPSG:3857) projects spherical coordinates onto a cylinder. The projection scale factor is:
$$k(\phi) = \frac{1}{\cos(\phi)}$$
At latitude $\phi = 50^\circ$ (e.g., Central Europe), $k \approx 1.5557$, meaning raw Mercator coordinates are expanded by $55.5\%$ compared to true ground meters. If uncorrected, a 3.5m lane becomes 5.44m in Unity, and vehicle speeds (e.g. 50 km/h) traverse incorrect real-world proportions.

**Canonical Transform Formula:**
Given the reference origin $(\phi_0, \lambda_0)$ and Earth equatorial radius $R = 6,378,137.0\text{ m}$:

1. Global Mercator coordinates (double precision):
   $$X_{\text{merc}}(\lambda) = R \cdot \lambda \cdot \left(\frac{\pi}{180}\right)$$
   $$Y_{\text{merc}}(\phi) = R \cdot \ln\left(\tan\left(\frac{\pi}{4} + \frac{\phi}{2} \cdot \frac{\pi}{180}\right)\right)$$

2. Local origin offsets (calculated in `double`):
   $$\Delta X = X_{\text{merc}}(\lambda) - X_{\text{merc}}(\lambda_0)$$
   $$\Delta Y = Y_{\text{merc}}(\phi) - Y_{\text{merc}}(\phi_0)$$

3. Ground scale normalization to local Unity coordinates:
   $$x_{\text{unity}} = (\text{float})\left(\Delta X \cdot \cos\left(\phi_0 \cdot \frac{\pi}{180}\right)\right)$$
   $$z_{\text{unity}} = (\text{float})\left(\Delta Y \cdot \cos\left(\phi_0 \cdot \frac{\pi}{180}\right)\right)$$
   $$y_{\text{unity}} = (\text{float})(\text{altitude}_{\text{wgs84}} - \text{originAltitude})$$

> **Scale Fidelity:** Over a $2\text{ km} \times 2\text{ km}$ area, scale distortion is $< 0.05\%$, preserving true road widths, turning radii, and braking distances.

### 2.3 Numerical Precision Guarantee
To prevent the 0.5m-1.0m vertex jitter observed in upstream OSM2Unity:
- All geodetic coordinates ($\phi, \lambda$) are stored and manipulated as `double` (64-bit IEEE 754).
- The difference $\Delta X = X(\lambda) - X(\lambda_0)$ is computed in `double` arithmetic *before* casting to `float`.
- In local space, for a $2000\text{m}$ radius, values range in $[-2000.0, +2000.0]$. At $2000\text{m}$, a 32-bit `float` has an epsilon of $2000 \times 2^{-24} \approx 0.00012\text{ m}$ ($0.12\text{ mm}$), completely eliminating precision loss.

---

## 3. Data Contracts & DTO Schemas

The canonical data structures are located under `UnityProject/Assets/Project/Runtime/MapData/`. They are pure C# structs/classes with zero Editor dependencies, making them runtime and Burst/Job safe.

### 3.1 Enumerations

#### `SourceConfidence`
Records the provenance and fidelity of each road attribute to prevent silent assumptions.
```csharp
public enum SourceConfidence : byte
{
    Explicit = 0,    // Directly parsed from OSM tag (e.g. lanes=3, maxspeed=50)
    Inferred = 1,    // Heuristically derived from highway class, defaults or geometry
    Overridden = 2   // Explicitly overridden by user configuration or profile
}
```

#### `RoadClass`
Normalized classification derived from the `highway=*` tag.
```csharp
public enum RoadClass : byte
{
    Motorway = 0,
    MotorwayLink = 1,
    Trunk = 2,
    TrunkLink = 3,
    Primary = 4,
    PrimaryLink = 5,
    Secondary = 6,
    SecondaryLink = 7,
    Tertiary = 8,
    TertiaryLink = 9,
    Unclassified = 10,
    Residential = 11,
    LivingStreet = 12,
    Service = 13,
    Pedestrian = 14,
    Track = 15,
    Other = 255
}
```

#### `OnewayType`
Captures directional travel permissions.
```csharp
public enum OnewayType : sbyte
{
    Backward = -1,   // Travel only opposite to OSM way node order (oneway=-1)
    TwoWay = 0,      // Bi-directional traffic permitted (oneway=no / absent)
    Forward = 1,     // Travel only in OSM way node order (oneway=yes / 1 / true)
    Reversible = 2   // Reversible lane / tidal flow (fallback to TwoWay for sim)
}
```

#### `TurnDirection` (Bitflags)
Molecules of lane connectivity and turn permissions (from `turn:lanes`).
```csharp
[System.Flags]
public enum TurnDirection : ushort
{
    None = 0,
    Straight = 1 << 0,
    Left = 1 << 1,
    Right = 1 << 2,
    SlightLeft = 1 << 3,
    SlightRight = 1 << 4,
    SharpLeft = 1 << 5,
    SharpRight = 1 << 6,
    UTurn = 1 << 7,
    All = Straight | Left | Right | SlightLeft | SlightRight | SharpLeft | SharpRight | UTurn
}
```

#### `TrafficControlType`
Identifies junction control systems.
```csharp
public enum TrafficControlType : byte
{
    Uncontrolled = 0,
    Yield = 1,           // highway=give_way
    Stop = 2,            // highway=stop
    TrafficSignal = 3,   // highway=traffic_signals
    RoundaboutYield = 4  // junction=roundabout rules
}
```

#### `RestrictionType`
Normalized relation restrictions (`type=restriction`).
```csharp
public enum RestrictionType : byte
{
    NoLeftTurn = 0,
    NoRightTurn = 1,
    NoStraightOn = 2,
    NoUTurn = 3,
    OnlyLeftTurn = 4,
    OnlyRightTurn = 5,
    OnlyStraightOn = 6
}
```

---

### 3.2 Core DTOs & Schemas

#### 1. `GeoAreaRequest`
The parameter contract submitted to download or build an area.
```csharp
[System.Serializable]
public struct GeoAreaRequest
{
    public double Latitude;           // Center latitude [-90.0, +90.0]
    public double Longitude;          // Center longitude [-180.0, +180.0]
    public float RadiusMeters;        // Extent radius in meters (e.g. 500m - 2000m)
    public bool IncludeBuildings;     // Whether to parse building footprints
    public bool IncludeVegetation;    // Whether to place trees / street furniture
    public string ProfileId;          // Regional rule profile (e.g. "DE_Urban", "US_Default")
    public bool ForceRefresh;         // Bypass local cache if true
}
```

#### 2. `MapMetadata`
Stores provenance, bounding boxes, and projection origin for exact round-tripping.
```csharp
[System.Serializable]
public class MapMetadata
{
    public string SourceHash;                 // SHA-256 hash of input request or XML file
    public string TimestampUtc;               // ISO 8601 generation timestamp
    public double OriginLatitude;             // Geodetic origin latitude
    public double OriginLongitude;            // Geodetic origin longitude
    public double OriginElevation;            // Geodetic origin elevation
    public float ScaleCorrection;             // cos(OriginLatitude) applied
    public Bounds BoundingBoxLocal;           // Encapsulating bounding box in local Unity coordinates
    public int SegmentCount;                  // Total canonical road segments
    public int LaneCount;                     // Total canonical directed lanes
    public int JunctionCount;                 // Total canonical junctions
    public int RestrictionCount;              // Total turn restrictions parsed
    public string AttributionNotice;          // "© OpenStreetMap contributors (ODbL)"
}
```

#### 3. `CanonicalRoadSegment`
Represents an uninterrupted stretch of road between intersections or attribute changes.
```csharp
[System.Serializable]
public class CanonicalRoadSegment
{
    public long SegmentId;                    // Deterministic stable ID: (OsmWayId << 16) | SubIndex
    public ulong OsmWayId;                    // Original OSM Way ID
    public string RoadName;                   // Road name tag or "Unnamed"
    public RoadClass RoadClass;               // Functional highway classification
    public OnewayType Oneway;                 // Directionality (Forward, Backward, TwoWay)
    public int ForwardLaneCount;              // Number of forward-travel lanes
    public int BackwardLaneCount;             // Number of backward-travel lanes
    public int TotalLaneCount;                // ForwardLaneCount + BackwardLaneCount
    public float TotalWidth;                  // Measured or inferred road width in meters
    public float ForwardWidth;                // Total width of forward carriageway
    public float BackwardWidth;               // Total width of backward carriageway
    public float SpeedLimitMps;               // Maximum speed in meters/second (e.g. 13.88m/s = 50km/h)
    public sbyte Layer;                       // OSM layer tag (-5 to +5, default 0)
    public bool IsBridge;                     // bridge=yes
    public bool IsTunnel;                     // tunnel=yes
    public bool IsRoundabout;                 // junction=roundabout
    
    // Geometry polyline in local Unity coordinates (X=East, Y=Elevation, Z=North)
    public Vector3[] Polyline;                // Reference centerline points
    public ulong[] OsmNodeIds;                // Corresponding OSM Node IDs
    
    // Contained directed lane identifiers
    public List<string> ForwardLaneIds;       // Ordered left-to-right or right-to-left
    public List<string> BackwardLaneIds;
    
    // Provenance confidence tracking
    public SourceConfidence LaneConfidence;
    public SourceConfidence WidthConfidence;
    public SourceConfidence SpeedConfidence;
}
```

#### 4. `CanonicalLane`
The atomic unit of vehicular navigation. Centerline points are **always oriented strictly in the direction of legal vehicle travel**.
```csharp
[System.Serializable]
public class CanonicalLane
{
    public string LaneId;                     // Stable ID: $"{SegmentId}_fwd_{laneIdx}" or $"{SegmentId}_bwd_{laneIdx}"
    public long ParentSegmentId;              // Owning segment ID
    public ulong OsmWayId;                    // Original OSM Way ID
    public int RelativeLaneIndex;             // Index within carriageway (0 = inner/centerline-adjacent)
    public int TravelDirection;               // +1 for Forward (along polyline), -1 for Backward
    public float Width;                       // Width of this specific lane in meters
    public float SpeedLimitMps;               // Lane-specific speed limit
    public TurnDirection TurnMask;            // Permitted turn maneuvers (from turn:lanes)
    
    // Centerline geometry ordered strictly in direction of vehicular movement
    public Vector3[] Centerline;
    public float Length;                      // Total arc length of lane centerline in meters
    
    // Network connectivity
    public List<string> SuccessorLaneIds;     // Downstream connected lane IDs
    public List<string> PredecessorLaneIds;   // Upstream feeder lane IDs
    
    public SourceConfidence Confidence;
}
```

#### 5. `CanonicalJunction`
Represents an intersection where two or more segments connect at grade.
```csharp
[System.Serializable]
public class CanonicalJunction
{
    public ulong JunctionId;                  // Typically OSM Node ID of intersection
    public Vector3 Position;                  // Local Unity coordinate (center of node)
    public sbyte Layer;                       // Vertical grade layer
    public TrafficControlType ControlType;    // Traffic light, stop sign, yield sign, etc.
    public float SignalCycleTime;             // Total cycle duration if signaled (default 60s)
    
    public List<long> ConnectedSegmentIds;    // Segments terminating/originating at this junction
    public List<string> IncomingLaneIds;      // Lanes entering the junction
    public List<string> OutgoingLaneIds;      // Lanes exiting the junction
    
    // Explicit maneuver transitions through intersection
    public List<LaneTurnConnection> TurnConnections;
}
```

#### 6. `LaneTurnConnection`
Defines an allowable path connecting an incoming lane to an outgoing lane through an intersection.
```csharp
[System.Serializable]
public struct LaneTurnConnection
{
    public string ConnectionId;               // $"{FromLaneId}->{ToLaneId}"
    public string FromLaneId;
    public string ToLaneId;
    public TurnDirection TurnType;            // Straight, Left, Right, UTurn
    public Vector3[] CurveGeometry;           // Cubic Bézier spline curve connecting incoming to outgoing lane
    public float Length;                      // Arc length of the turn path
    public byte ConflictGroup;                // Phase group index for traffic signal assignment
}
```

#### 7. `TurnRestriction`
Enforces legal routing prohibitions from OSM restriction relations.
```csharp
[System.Serializable]
public class TurnRestriction
{
    public ulong RelationId;                  // OSM Relation ID
    public RestrictionType RestrictionType;   // NoLeftTurn, OnlyRightTurn, etc.
    public ulong FromWayId;                   // Feeder OSM Way
    public ulong ViaNodeId;                   // Intersection node (or via way)
    public ulong ToWayId;                     // Disallowed or mandatory exit OSM Way
    public bool IsBanned;                     // true for "no_*", false for "only_*"
}
```

#### 8. `RoadNetworkData` (Top-Level Aggregate Contract)
The complete serialized map container passed to mesh renderers, traffic graph bakers, and navmesh builders.
```csharp
[System.Serializable]
public class RoadNetworkData
{
    public MapMetadata Metadata;
    public List<CanonicalRoadSegment> Segments;
    public List<CanonicalLane> Lanes;
    public List<CanonicalJunction> Junctions;
    public List<TurnRestriction> Restrictions;
    
    // Quick-lookup indexes (populated on load)
    [System.NonSerialized] public Dictionary<long, CanonicalRoadSegment> SegmentMap;
    [System.NonSerialized] public Dictionary<string, CanonicalLane> LaneMap;
    [System.NonSerialized] public Dictionary<ulong, CanonicalJunction> JunctionMap;
    
    public void BuildIndexes()
    {
        SegmentMap = new Dictionary<long, CanonicalRoadSegment>(Segments.Count);
        foreach (var seg in Segments) SegmentMap[seg.SegmentId] = seg;
        
        LaneMap = new Dictionary<string, CanonicalLane>(Lanes.Count);
        foreach (var lane in Lanes) LaneMap[lane.LaneId] = lane;
        
        JunctionMap = new Dictionary<ulong, CanonicalJunction>(Junctions.Count);
        foreach (var junc in Junctions) JunctionMap[junc.JunctionId] = junc;
    }
}
```

---

## 4. OSM Tag Resolution & Fallback Matrix (F-03)

Real OSM data contains omissions and non-uniform tagging. The parser applies strict fallback rules while stamping `SourceConfidence` to maintain data provenance.

### 4.1 Directionality & Oneway Rules

| Condition | Inferred `OnewayType` | Confidence |
|---|---|---|
| `oneway=yes` \| `1` \| `true` | `OnewayType.Forward` | `Explicit` |
| `oneway=-1` \| `reverse` | `OnewayType.Backward` | `Explicit` |
| `oneway=no` \| `0` \| `false` | `OnewayType.TwoWay` | `Explicit` |
| `junction=roundabout` (regardless of `oneway` tag) | `OnewayType.Forward` | `Explicit` |
| `highway=motorway` \| `motorway_link` (no `oneway` tag) | `OnewayType.Forward` | `Inferred` |
| Unspecified on ordinary road (`primary`, `residential`, etc.) | `OnewayType.TwoWay` | `Inferred` |

> [!IMPORTANT]
> **Handling `oneway=-1`:** When `OnewayType.Backward` is parsed, the vehicle traffic flow runs from `OsmWay.NodeIDs[last]` to `OsmWay.NodeIDs[0]`. The lane centerline for downstream simulation is inverted so vehicles travel in the correct direction, satisfying Acceptance Test `T-05`.

---

### 4.2 Lane Count Resolution

1. **Explicit Forward / Backward Tags:**
   - If `lanes:forward` ($L_f$) and `lanes:backward` ($L_b$) exist:
     $$\text{ForwardLanes} = L_f, \quad \text{BackwardLanes} = L_b, \quad \text{TotalLanes} = L_f + L_b$$
     Tagged as `SourceConfidence.Explicit`.

2. **Total Lanes Tag (`lanes` = $L$):**
   - If `Oneway == Forward`: $\text{ForwardLanes} = L, \quad \text{BackwardLanes} = 0$.
   - If `Oneway == Backward`: $\text{ForwardLanes} = 0, \quad \text{BackwardLanes} = L$.
   - If `Oneway == TwoWay`:
     - If $L$ is even: $\text{ForwardLanes} = L/2, \quad \text{BackwardLanes} = L/2$.
     - If $L$ is odd (e.g. $L=3$, such as a passing lane):
       $\text{ForwardLanes} = \lceil L/2 \rceil = 2, \quad \text{BackwardLanes} = \lfloor L/2 \rfloor = 1$ (unless `lanes:both_ways=1` is specified).

3. **Missing Lane Tags (Class Fallbacks):**
   If no lane tags exist, default values are assigned and marked `SourceConfidence.Inferred`:

| Highway Class | Default Forward Lanes | Default Backward Lanes | Default Total |
|---|---|---|---|
| `motorway` | 2 | 0 (oneway) | 2 |
| `motorway_link` | 1 | 0 (oneway) | 1 |
| `trunk` / `primary` | 1 | 1 | 2 |
| `secondary` / `tertiary` | 1 | 1 | 2 |
| `residential` / `unclassified` | 1 | 1 | 2 |
| `living_street` / `service` | 1 | 1 (shared yield) | 1 or 2 |

---

### 4.3 Road Width & Lane Width Fallbacks

1. If `width` tag exists: `TotalWidth = float.Parse(width)`. Individual lane width $w = \text{TotalWidth} / \text{TotalLanes}$.
2. If `width:lanes` exists: widths are parsed per pipe token (e.g. `3.5|3.0|3.5`).
3. Otherwise, lane widths default according to functional road class:

| Highway Class | Default Lane Width ($m$) | Typical Shoulder/Border ($m$) |
|---|---|---|
| `motorway` | 3.75 m | 0.5 m |
| `trunk` / `primary` | 3.50 m | 0.25 m |
| `secondary` | 3.25 m | 0.25 m |
| `tertiary` / `unclassified` | 3.00 m | 0.15 m |
| `residential` | 2.75 m | 0.10 m |
| `service` / `living_street` | 2.50 m | 0.00 m |

---

### 4.4 Turn Lanes Parsing (`turn:lanes`)

OSM uses pipe-separated strings to declare lane directions from left to right in direction of travel:
`turn:lanes = left|through|through;right`

Tokens are parsed into `TurnDirection` bitflags:
- `none` / empty $\rightarrow$ `TurnDirection.Straight` (or `All` if approaching an intersection)
- `through` $\rightarrow$ `TurnDirection.Straight`
- `left` $\rightarrow$ `TurnDirection.Left`
- `right` $\rightarrow$ `TurnDirection.Right`
- `slight_left` $\rightarrow$ `TurnDirection.SlightLeft`
- `slight_right` $\rightarrow$ `TurnDirection.SlightRight`
- `sharp_left` $\rightarrow$ `TurnDirection.SharpLeft`
- `sharp_right` $\rightarrow$ `TurnDirection.SharpRight`
- `reverse` / `u_turn` $\rightarrow$ `TurnDirection.UTurn`
- Multiple semicolon tokens (`through;right`) are combined using bitwise OR (`Straight | Right`).

---

### 4.5 Speed Limits (`maxspeed`)

- String values are parsed handling metric and imperial units:
  - `50` $\rightarrow 50\text{ km/h} = 13.89\text{ m/s}$
  - `30 mph` $\rightarrow 30 \times 1.60934 = 48.28\text{ km/h} = 13.41\text{ m/s}$
  - `DE:rural` $\rightarrow 100\text{ km/h} = 27.78\text{ m/s}$
  - `DE:urban` $\rightarrow 50\text{ km/h} = 13.89\text{ m/s}$
  - `walk` $\rightarrow 10\text{ km/h} = 2.78\text{ m/s}$
- If unspecified, defaults apply:
  - `motorway`: $120\text{ km/h}$ ($33.33\text{ m/s}$)
  - `primary`: $80\text{ km/h}$ ($22.22\text{ m/s}$)
  - `secondary`: $60\text{ km/h}$ ($16.67\text{ m/s}$)
  - `residential`: $30\text{ km/h}$ ($8.33\text{ m/s}$)

---

### 4.6 Grade Separation (`layer`, `bridge`, `tunnel`) & Intersection Prevention

> [!WARNING]
> **Grade Separation Invariant (Goal.md Section 3.4 & T-12):**
> If two ways geometrically intersect in 2D space ($X, Z$), but belong to different vertical layers (e.g. `layer=1` bridge crossing over ground road `layer=0`):
> - They **MUST NOT** be split into a common intersection node.
> - No `CanonicalJunction` or `LaneTurnConnection` shall be created between them.
> - Vehicles traveling on the bridge must never turn onto the lower roadway.

Rules:
1. `layer` tag is parsed as signed integer $[-5, +5]$. Default is `0`.
2. `bridge=yes` elevates the segment (`Layer = max(1, Layer)` if unstated).
3. `tunnel=yes` lowers the segment (`Layer = min(-1, Layer)` if unstated).
4. A junction node is only valid if all intersecting ways share identical `Layer` attributes. If an OSM node is mistakenly shared between ways with differing layers, the parser duplicates the node at the separated layer height.

---

### 4.7 Restriction Relations (`type=restriction`)

Turn restrictions prohibit specific turn maneuvers at intersections.
Members parsed from OSM XML:
- `from` (type: way): The entry road segment.
- `via` (type: node or way): The junction node or intermediate link.
- `to` (type: way): The prohibited or mandatory exit road segment.

During junction graph baking, the router checks active restrictions:
- If `IsBanned` is true (`no_left_turn`, `no_right_turn`, `no_u_turn`), the corresponding connection is pruned from the lane graph.
- If `IsBanned` is false (`only_straight_on`, `only_right_turn`), all other outbound connections from that lane are pruned, forcing vehicles into the mandatory maneuver.

---

## 5. Overpass Acquisition & Local Caching Strategy (F-01)

### 5.1 Query Construction & Boundary Buffer Policy

To download map data for a location $(\text{Lat}, \text{Lon}, \text{Radius})$, an Overpass QL query is executed.

#### The Boundary Clipping Problem
A naive query with `(around:radius, lat, lon)` retrieves ways that intersect the circle, but ways crossing the outer circumference would have their external nodes cut off. If vehicles spawn or travel near the edge, they would encounter artificial dead-ends.

#### Buffer Solution
The engine queries with an expanded **Buffer Margin** of $+20\%$ (minimum $+150\text{m}$):
$$\text{QueryRadius} = \max(\text{RadiusMeters} \cdot 1.20, \text{RadiusMeters} + 150)$$

**Standard Overpass QL Query Template:**
```overpassql
[out:xml][timeout:35];
(
  way["highway"](around:{QueryRadius},{Latitude},{Longitude});
  relation["type"="restriction"](around:{QueryRadius},{Latitude},{Longitude});
  relation["building"](around:{QueryRadius},{Latitude},{Longitude});
  way["building"](around:{QueryRadius},{Latitude},{Longitude});
);
(._; >;);
out body;
```

---

### 5.2 Deterministic Local Caching Protocol

Every request is assigned a stable SHA-256 fingerprint:
$$\text{Payload} = \text{FormattableString}(\text{Lat:F6}, \text{Lon:F6}, \text{Radius:F0}, \text{IncludeBuildings})$$
$$\text{CacheKey} = \text{SHA256}(\text{Payload})$$

#### File Layout
Cache files are stored in `UnityProject/Assets/Project/Cache/OSM/` (Editor project-relative) or `Application.persistentDataPath/OSMCache/` (standalone builds):
```
Cache/OSM/
  ├── 8f3a1e2b4c5d6e7f.osm          # Raw OSM XML response
  ├── 8f3a1e2b4c5d6e7f.meta.json    # Cache metadata (timestamp, coordinates, size)
```

#### Metadata Manifest (`<hash>.meta.json`)
```json
{
  "cacheKey": "8f3a1e2b4c5d6e7f",
  "request": {
    "latitude": 50.775345,
    "longitude": 6.083887,
    "radiusMeters": 500.0,
    "includeBuildings": false
  },
  "createdUtc": "2026-11-12T01:50:00Z",
  "bytes": 2481920,
  "nodeCount": 6420,
  "wayCount": 1180,
  "relationCount": 42
}
```

#### Cache Decision Flow
```
[User Requests Lat, Lon, Radius]
             |
             v
   Compute CacheKey (SHA256)
             |
   Exists on disk? -------[YES]------> Verify file integrity
             |                                |
            [NO]                         Valid? --[YES]--> Load cached XML (Offline Mode)
             |                                |
             |                               [NO]
             v                                |
   Execute Overpass HTTP Query <--------------+
             |
   HTTP 200 OK & Valid XML?
     |                  \
   [YES]                [NO]
     |                    \
   Write .osm + .meta     Log diagnostic error, abort safely;
   Return fresh XML       keep previous scene intact
```

---

### 5.3 Resilient Network Execution

The Overpass client implements enterprise-grade HTTP communication:
1. **Mirror Rotation:** Primary endpoint: `https://overpass-api.de/api/interpreter`. Fallback mirrors: `https://lz4.overpass-api.de/api/interpreter`, `https://overpass.kumi.systems/api/interpreter`.
2. **Rate Limit & Retry Handling:**
   - Detects HTTP 429 ("Too Many Requests") or HTTP 504 ("Gateway Timeout").
   - Implements exponential backoff: Delay $t = 2^{\text{attempt}} + \text{jitter}$ (1s, 2s, 4s).
   - Maximum 3 retry attempts before falling back to secondary mirror.
3. **Cancellation & Progress:**
   - Integrates `System.Threading.CancellationToken` so the user can abort long-running requests via UI without hanging Unity Editor.
   - Non-blocking async/await (`UnityWebRequest` or `System.Net.Http.HttpClient`).

---

## 6. Downstream Adapter Contracts

### 6.1 To OSM2Unity Procedural Road Mesh (`RoadMaker`)
`RoadMaker` reads from `CanonicalRoadSegment` instead of raw `OsmWay`:
- Centerline points: `segment.Polyline` (already in local Unity meters).
- Carriageway half-widths: `segment.ForwardWidth` and `segment.BackwardWidth`.
- Per-lane boundary lines: calculated as continuous ribbon offsets from `lane.Centerline`.
- Materials applied via `segment.RoadClass` mapping.

### 6.2 To OSMTrafficSim ECS Simulation (`RoadGraph` / BlobAsset)
`TrafficGraphAdapter` transforms canonical records into ECS entities or a `BlobAsset`:
- `CanonicalRoadSegment` $\rightarrow$ `RoadSegment` component data (`SegmentId`, `StartNodeId`, `EndNodeId`, `Direction`, `LaneNumber`, `MaxSpeed`).
- `CanonicalJunction` $\rightarrow$ `RoadNode` component data (`Position`, `ConnectionSegIds` 2x3 matrix, `ActiveConnection`).
- Legal lane connections $\rightarrow$ successor indices for vehicle path choice.
- Traffic signals $\rightarrow$ signal phase countdowns in `RoadNode`.

### 6.3 To AI Navigation (`NavMeshSurface`)
- Road meshes generated by `RoadMaker` and junction meshes from `Intersection` carry `MeshCollider` and `NavMeshModifier` (Walkable).
- `NavMeshBaker` triggers `NavMeshSurface.BuildNavMesh()` strictly on the generated geometry root.
- The NavMesh validates overall reachability, while vehicles follow `CanonicalLane.Centerline` for legal lane discipline.

---

## 7. Acceptance Criteria & Test Verification

| Test ID | Requirement | Verification Method |
|---|---|---|
| **T-01** | Valid Lat/Lon/Radius 500m | Generates canonical model with correct metadata and non-zero segments. |
| **T-02** | Invalid coordinates (lat > 90) | Validates inputs, throws descriptive `ArgumentOutOfRangeException`, no corruption. |
| **T-03** | Offline cache playback | Network disconnected; identical request loads from `<hash>.osm` with identical checksum. |
| **T-04** | `oneway=yes` | Produces lanes only with direction $+1$; successor links strictly forward. |
| **T-05** | `oneway=-1` | Inverts centerline order; vehicles navigate backward relative to OSM way nodes. |
| **T-06** | Two-way 2+1 road | Produces 2 forward lanes and 1 backward lane with distinct centerlines. |
| **T-07** | Explicit `width` tag | `CanonicalRoadSegment.TotalWidth` matches OSM value to within $0.01\text{m}$. |
| **T-08** | Inferred fallbacks | Missing lanes/widths flagged with `SourceConfidence.Inferred`. |
| **T-09** | Restriction `no_left_turn` | Left-turning `LaneTurnConnection` is excluded from junction connection list. |
| **T-12** | Grade separation overpass | Bridge (`Layer=1`) crossing ground (`Layer=0`) does not create a junction node. |
