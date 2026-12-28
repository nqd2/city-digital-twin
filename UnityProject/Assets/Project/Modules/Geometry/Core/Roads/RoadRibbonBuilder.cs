using System.Collections.Generic;
using Project.Geometry.Core.Common;
using Project.RoadNetwork;
using UnityEngine;

namespace Project.Geometry.Core.Roads
{
    /// <summary>
    /// Pure C# road ribbon mesh blueprint builder with smooth width taper support.
    /// </summary>
    internal static class RoadRibbonBuilder
    {
        public static MeshBlueprint BuildMultiRunRibbonBlueprint(
            string meshName,
            List<List<Vector3>> runs,
            float leftOffset,
            float rightOffset,
            float layerElevation,
            RoadWidthTaperSolver taperSolver = null,
            long segmentId = 0L)
        {
            var blueprint = new MeshBlueprint(meshName);
            var vertices = blueprint.Vertices;
            var uvs = blueprint.Uvs;
            var normals = blueprint.Normals;
            var indices = blueprint.GetSubmeshTriangles(0);

            bool useTaper = taperSolver != null && segmentId != 0L && taperSolver.HasTaper(segmentId);

            foreach (var sampledPoints in runs)
            {
                if (sampledPoints == null || sampledPoints.Count < 2) continue;

                float totalRunLen = 0f;
                for (int k = 1; k < sampledPoints.Count; k++)
                    totalRunLen += Vector3.Distance(sampledPoints[k - 1], sampledPoints[k]);

                Vector3 prevRight = Vector3.zero;
                Vector3 prevLeft = Vector3.zero;
                Vector3 prevCenter = Vector3.zero;
                float prevLeftOff = leftOffset;
                float prevRightOff = rightOffset;
                float distAlong = 0f;

                for (int i = 0; i < sampledPoints.Count; i++)
                {
                    Vector3 current = sampledPoints[i];
                    current.y += layerElevation;

                    if (i > 0)
                    {
                        distAlong += Vector3.Distance(prevCenter, current);
                    }

                    Vector3 forward;
                    if (i == 0)
                        forward = (sampledPoints[1] - sampledPoints[0]).normalized;
                    else if (i == sampledPoints.Count - 1)
                        forward = (sampledPoints[i] - sampledPoints[i - 1]).normalized;
                    else
                    {
                        Vector3 d1 = (sampledPoints[i] - sampledPoints[i - 1]).normalized;
                        Vector3 d2 = (sampledPoints[i + 1] - sampledPoints[i]).normalized;
                        forward = (d1 + d2).normalized;
                    }
                    if (forward.sqrMagnitude < 1e-4f) forward = Vector3.forward;

                    float curLeftOff = leftOffset;
                    float curRightOff = rightOffset;
                    if (useTaper)
                    {
                        taperSolver.EvaluateOffsets(segmentId, distAlong, totalRunLen, leftOffset, rightOffset, out curLeftOff, out curRightOff);
                    }

                    Vector3 rightNormal = Vector3.Cross(Vector3.up, forward).normalized;
                    Vector3 rightPt = current + rightNormal * curRightOff;
                    Vector3 leftPt = current - rightNormal * curLeftOff;

                    if (i > 0)
                    {
                        int baseIdx = vertices.Count;
                        float segLen = Vector3.Distance(prevCenter, current);
                        float vCoord0 = (distAlong - segLen) * 0.1f;
                        float vCoord1 = distAlong * 0.1f;

                        vertices.Add(prevLeft);
                        vertices.Add(prevRight);
                        vertices.Add(leftPt);
                        vertices.Add(rightPt);

                        uvs.Add(new Vector2(-prevLeftOff * 0.1f, vCoord0));
                        uvs.Add(new Vector2(prevRightOff * 0.1f, vCoord0));
                        uvs.Add(new Vector2(-curLeftOff * 0.1f, vCoord1));
                        uvs.Add(new Vector2(curRightOff * 0.1f, vCoord1));

                        normals.Add(Vector3.up);
                        normals.Add(Vector3.up);
                        normals.Add(Vector3.up);
                        normals.Add(Vector3.up);

                        indices.Add(baseIdx);
                        indices.Add(baseIdx + 2);
                        indices.Add(baseIdx + 1);

                        indices.Add(baseIdx + 1);
                        indices.Add(baseIdx + 2);
                        indices.Add(baseIdx + 3);
                    }

                    prevCenter = current;
                    prevRight = rightPt;
                    prevLeft = leftPt;
                    prevLeftOff = curLeftOff;
                    prevRightOff = curRightOff;
                }
            }

            return blueprint;
        }
    }
}
