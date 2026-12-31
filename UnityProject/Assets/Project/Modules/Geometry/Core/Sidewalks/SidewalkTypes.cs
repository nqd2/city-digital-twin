using Project.Geometry.Core.Common;
using Project.Geometry.Core.Roads;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Sidewalks
{
    public struct ObstacleFootprint
    {
        public Vector2 Min;
        public Vector2 Max;
        public Vector2[] PolyXZ;
    }

    internal struct VehicularRoadRef
    {
        public long SegmentId;
        public bool DirectionalClearance;
        public bool CanShareMedian;
        public float LeftWidth;
        public float RightWidth;
        public float TotalLength;
        public float[] CumDist;
        public RoadWidthTaperSolver TaperSolver;
        public Vector2 Min;
        public Vector2 Max;
        public Vector3[] Polyline;
    }

    internal sealed class SidewalkRun
    {
        public int RunId;
        public long SegmentId;
        public float SideSign;
        public Vector3[] EdgePts;
        public Vector3[] OutDirs;
        public float[] Widths;
        public int Start;
        public int End;
    }

    internal struct RunEndpoint
    {
        public int RunId;
        public bool IsStart;
        public long SegmentId;
        public Vector3 EdgePos;
        public Vector3 TangentOut;
        public Vector3 OutDir;
        public float WalkWidth;
        public float KerbHeight;
        public float AlleyHalfWidth;
        public bool IsVirtualAnchor;
        public bool OutIsRightOfTangent;
        public bool Used;
    }

    internal struct EndpointPair
    {
        public int A;
        public int B;
        public float Score;
        public Vector3 P0, P1, P2, P3;
        public Vector3 F0, F1;
        public float H0, H1;
    }

    internal sealed class SidewalkMeshSet
    {
        public readonly MeshBlueprint Sidewalk = new MeshBlueprint("Street_Sidewalks_Mesh", 1024);
        public readonly MeshBlueprint Kerb = new MeshBlueprint("Street_Kerbs_Mesh", 1024);
        public readonly MeshBlueprint CornerApron = new MeshBlueprint("Street_CornerAprons_Mesh", 256);
    }

    internal static class SidewalkMetrics
    {
        public const float KerbHeight = 0.22f;
        public const float StreamedKerbHeight = 0.16f;
        public const float AlleyRampKerbHeight = 0.01f;
        public const float KerbWidth = 0.27f;
        public const float KerbSlopeRun = 0.08f;
        public const float StreamedSkirtBottomY = -0.14f;
        public const float StreamedKerbBaseY = -0.05f;
        public const float SampleSpacing = 1.0f;
        public const float MinSidewalkWidth = 0.25f;

        public static readonly Vector2[] KerbProfile =
        {
            new Vector2(0.00f, 0.00f),
            new Vector2(KerbSlopeRun, KerbHeight),
            new Vector2(KerbWidth, KerbHeight),
        };

        public static readonly Vector2[] StreamedKerbProfile =
        {
            new Vector2(0.00f, StreamedKerbBaseY),
            new Vector2(KerbSlopeRun, StreamedKerbHeight),
            new Vector2(KerbWidth, StreamedKerbHeight),
        };

        public static float GetSidewalkWidth(CanonicalRoadSegment segment) =>
            segment.IsNarrowAlley ? 0f : GetSidewalkWidth(segment.RoadClass);

        public static float GetSidewalkWidth(RoadClass rc)
        {
            switch (rc)
            {
                case RoadClass.Trunk:
                case RoadClass.TrunkLink:
                case RoadClass.Primary:
                case RoadClass.PrimaryLink:
                case RoadClass.Secondary:
                case RoadClass.SecondaryLink:
                    return 2.5f;
                case RoadClass.Tertiary:
                case RoadClass.TertiaryLink:
                case RoadClass.Unclassified:
                case RoadClass.Residential:
                    return 1.8f;
                case RoadClass.LivingStreet:
                case RoadClass.Service:
                    return 1.5f;
                default:
                    return 0f;
            }
        }
    }
}
