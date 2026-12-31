using System;
using System.Collections.Generic;
using Project.Geometry.Core.Common;
using UnityEngine;

namespace Project.Geometry.Core.Buildings
{
    /// <summary>
    /// Pure C# procedural tower & tube-house facade geometry builder writing into <see cref="MeshBlueprint"/>.
    /// </summary>
    internal static class ProceduralFacadeBuilder
    {
        public static void BuildTowerWalls(
            Vector3[] localBase,
            float height,
            string buildingType,
            uint hash,
            Vector4 seedPos,
            ITrimAtlasProvider atlas,
            MeshBlueprint bp)
        {
            TrimRegion style = PickTowerStyle(buildingType, hash);
            Rect gridRect = atlas.GetUvRect(style);
            Color gridCol = atlas.GetVertexColor(style);

            Rect plinthRect = atlas.GetUvRect(TrimRegion.Concrete);
            Color plinthCol = atlas.GetVertexColor(TrimRegion.Concrete);

            int n = localBase.Length;
            float plinthY = -0.35f;
            var wallIndices = bp.GetSubmeshTriangles(0);

            for (int i = 0; i < n; i++)
            {
                Vector3 p1 = localBase[i];
                Vector3 p2 = localBase[(i + 1) % n];
                float wallLen = Vector3.Distance(p1, p2);
                if (wallLen < 0.1f) continue;

                Vector3 edge = (p2 - p1) / wallLen;
                Vector3 outNorm = Vector3.Cross(Vector3.up, edge).normalized;

                AddOutwardQuad(
                    p1 + Vector3.up * plinthY, p2 + Vector3.up * plinthY,
                    p1, p2,
                    outNorm, plinthRect, Vector2.zero, Vector2.zero, seedPos, plinthCol,
                    bp, wallIndices);

                float halfW = wallLen * 0.5f;
                float halfH = height * 0.5f;
                AddOutwardQuad(
                    p1, p2,
                    p1 + Vector3.up * height, p2 + Vector3.up * height,
                    outNorm, gridRect,
                    new Vector2(-halfW, -halfH), new Vector2(halfW, halfH),
                    seedPos, gridCol,
                    bp, wallIndices);

                // Ground-floor podium canopy ledge so tall towers look grounded at eye level
                if (height >= 10.0f && wallLen >= 6.0f)
                {
                    float podiumY = Mathf.Min(3.8f, height * 0.28f);
                    AddProjectingBox(
                        p1, p2, podiumY, podiumY + 0.24f, 0.0f, 0.45f,
                        outNorm, plinthRect, plinthCol, seedPos, bp, wallIndices);
                }
            }
        }

        public static TrimRegion PickTowerStyle(string buildingType, uint hash)
        {
            if (string.Equals(buildingType, "office", StringComparison.OrdinalIgnoreCase)
                || string.Equals(buildingType, "commercial", StringComparison.OrdinalIgnoreCase))
            {
                return (hash & 1) == 0 ? TrimRegion.GridCurtain : TrimRegion.GridStripe;
            }
            if (string.Equals(buildingType, "university", StringComparison.OrdinalIgnoreCase)
                || string.Equals(buildingType, "civic", StringComparison.OrdinalIgnoreCase)
                || string.Equals(buildingType, "hospital", StringComparison.OrdinalIgnoreCase))
            {
                return TrimRegion.GridPunched;
            }
            if (string.Equals(buildingType, "apartments", StringComparison.OrdinalIgnoreCase))
            {
                return (hash % 3 == 0) ? TrimRegion.GridPunched : TrimRegion.GridResLoggia;
            }

            switch (hash % 4)
            {
                case 0: return TrimRegion.GridResLoggia;
                case 1: return TrimRegion.GridPunched;
                case 2: return TrimRegion.GridStripe;
                default: return TrimRegion.GridCurtain;
            }
        }

        public static void BuildTubeStyleProceduralWalls(
            Vector3[] localBase,
            float height,
            int levels,
            Vector2 nearestRoadDir,
            uint hash,
            Vector4 seedPos,
            ITrimAtlasProvider atlas,
            MeshBlueprint bp)
        {
            Rect plasterRect = atlas.GetUvRect(TrimRegion.Plaster);
            Color plasterCol = atlas.GetVertexColor(TrimRegion.Plaster);

            Rect corniceRect = atlas.GetUvRect(TrimRegion.Cornice);
            Color corniceCol = atlas.GetVertexColor(TrimRegion.Cornice);

            Rect concreteRect = atlas.GetUvRect(TrimRegion.Concrete);
            Color concreteCol = atlas.GetVertexColor(TrimRegion.Concrete);

            Rect glassWinRect = atlas.GetUvRect(TrimRegion.GlassWin);
            Color glassWinCol = atlas.GetVertexColor(TrimRegion.GlassWin);

            Rect shutterRect = atlas.GetUvRect(TrimRegion.Shutter);
            Color shutterCol = atlas.GetVertexColor(TrimRegion.Shutter);

            TrimRegion[] groundDoorPool =
            {
                TrimRegion.FoldGate,
                TrimRegion.Roller,
                TrimRegion.WoodDoor,
                TrimRegion.Interior
            };

            int n = localBase.Length;
            float floorH = height / levels;
            float plinthY = -0.35f;
            var wallIndices = bp.GetSubmeshTriangles(0);

            for (int i = 0; i < n; i++)
            {
                Vector3 p1 = localBase[i];
                Vector3 p2 = localBase[(i + 1) % n];
                float wallLen = Vector3.Distance(p1, p2);
                if (wallLen < 0.1f) continue;

                Vector3 edge = (p2 - p1) / wallLen;
                Vector3 outNorm = Vector3.Cross(Vector3.up, edge).normalized;
                Vector2 out2D = new Vector2(outNorm.x, outNorm.z);

                bool isFacade = Vector2.Dot(out2D, nearestRoadDir) > 0.4f;

                AddOutwardQuad(
                    p1 + Vector3.up * plinthY, p2 + Vector3.up * plinthY,
                    p1, p2,
                    outNorm, concreteRect, Vector2.zero, Vector2.zero, seedPos, concreteCol,
                    bp, wallIndices);

                int bays = Mathf.Max(1, Mathf.RoundToInt(wallLen / 4.0f));
                float bayLen = wallLen / bays;

                for (int lvl = 0; lvl < levels; lvl++)
                {
                    float y0 = lvl * floorH;
                    float y1 = (lvl + 1) * floorH;
                    float corniceH = Mathf.Min(0.18f, floorH * 0.06f);
                    float yBodyTop = y1 - corniceH;

                    for (int b = 0; b < bays; b++)
                    {
                        Vector3 b0 = Vector3.Lerp(p1, p2, (float)b / bays);
                        Vector3 b1 = Vector3.Lerp(p1, p2, (float)(b + 1) / bays);
                        uint cellHash = hash ^ (uint)(i * 73856093 ^ lvl * 19349663 ^ b * 83492791);

                        if (isFacade && bayLen >= 2.2f)
                        {
                            if (lvl == 0)
                            {
                                var gfType = groundDoorPool[cellHash % (uint)groundDoorPool.Length];
                                Rect doorRect = atlas.GetUvRect(gfType);
                                Color doorCol = atlas.GetVertexColor(gfType);

                                float doorTopY = Mathf.Min(y0 + 2.75f, yBodyTop - 0.15f);
                                EmitFramedPanel(
                                    b0, b1, y0, yBodyTop, outNorm,
                                    0.15f, 0.85f, y0, doorTopY,
                                    plasterRect, plasterCol, doorRect, doorCol,
                                    seedPos, bp, wallIndices, recessDepth: 0.14f);

                                // 3D projecting horizontal signboard box above ground-floor opening
                                if (yBodyTop - doorTopY >= 0.35f)
                                {
                                    var signReg = (cellHash & 1) == 0 ? TrimRegion.SignA : TrimRegion.SignB;
                                    Rect signRect = atlas.GetUvRect(signReg);
                                    Color signCol = atlas.GetVertexColor(signReg);
                                    Vector3 s0 = Vector3.Lerp(b0, b1, 0.08f);
                                    Vector3 s1 = Vector3.Lerp(b0, b1, 0.92f);
                                    AddProjectingBox(
                                        s0, s1, doorTopY + 0.04f, yBodyTop - 0.04f, 0.0f, 0.18f,
                                        outNorm, signRect, signCol, seedPos, bp, wallIndices);
                                }

                                // 3D sloped shopfront awning on alternating street-facing bays
                                if ((cellHash % 3) != 0 && doorTopY >= 2.55f)
                                {
                                    Rect awnRect = atlas.GetUvRect((cellHash & 2) == 0 ? TrimRegion.SignA : TrimRegion.Corrugated);
                                    Color awnCol = (cellHash & 2) == 0 ? new Color(0.76f, 0.22f, 0.20f, 0f) : new Color(0.24f, 0.50f, 0.68f, 0f);
                                    Vector3 a0 = Vector3.Lerp(b0, b1, 0.08f);
                                    Vector3 a1 = Vector3.Lerp(b0, b1, 0.92f);
                                    AddSlopedAwning(a0, a1, doorTopY + 0.02f, doorTopY - 0.30f, 0.82f, outNorm, awnRect, awnCol, seedPos, bp, wallIndices);
                                }
                            }
                            else
                            {
                                bool useShutter = (cellHash % 3) == 0;
                                Rect winRect = useShutter ? shutterRect : glassWinRect;
                                Color winCol = useShutter ? shutterCol : glassWinCol;

                                float sillY = y0 + floorH * 0.27f;
                                float headY = y0 + floorH * 0.78f;
                                EmitFramedPanel(
                                    b0, b1, y0, yBodyTop, outNorm,
                                    0.24f, 0.76f, sillY, headY,
                                    plasterRect, plasterCol, winRect, winCol,
                                    seedPos, bp, wallIndices, recessDepth: 0.12f);

                                // 3D projecting rain hood (ô văng) & window sill for upper street-facing windows
                                Vector3 w0 = Vector3.Lerp(b0, b1, 0.20f);
                                Vector3 w1 = Vector3.Lerp(b0, b1, 0.80f);
                                AddProjectingBox(w0, w1, headY, headY + 0.11f, 0.0f, 0.28f, outNorm, corniceRect, corniceCol, seedPos, bp, wallIndices);
                                AddProjectingBox(w0, w1, sillY - 0.08f, sillY, 0.0f, 0.10f, outNorm, corniceRect, corniceCol, seedPos, bp, wallIndices);
                            }
                        }
                        else if (!isFacade && bayLen >= 3.0f && lvl > 0 && (cellHash % 3) == 0)
                        {
                            float sillY = y0 + floorH * 0.30f;
                            float headY = y0 + floorH * 0.72f;
                            EmitFramedPanel(
                                b0, b1, y0, yBodyTop, outNorm,
                                0.35f, 0.65f, sillY, headY,
                                plasterRect, plasterCol, glassWinRect, glassWinCol,
                                seedPos, bp, wallIndices);
                        }
                        else
                        {
                            AddOutwardQuad(
                                b0 + Vector3.up * y0, b1 + Vector3.up * y0,
                                b0 + Vector3.up * yBodyTop, b1 + Vector3.up * yBodyTop,
                                outNorm, plasterRect, Vector2.zero, Vector2.zero, seedPos, plasterCol,
                                bp, wallIndices);
                        }
                    }

                    AddOutwardQuad(
                        p1 + Vector3.up * yBodyTop, p2 + Vector3.up * yBodyTop,
                        p1 + Vector3.up * y1, p2 + Vector3.up * y1,
                        outNorm, corniceRect, Vector2.zero, Vector2.zero, seedPos, corniceCol,
                        bp, wallIndices);
                }
            }
        }

        private static void EmitFramedPanel(
            Vector3 b0, Vector3 b1, float yBot, float yTop, Vector3 outNorm,
            float uMin, float uMax, float panelBot, float panelTop,
            Rect wallRect, Color wallCol, Rect panelRect, Color panelCol,
            Vector4 seedPos, MeshBlueprint bp, List<int> indices,
            float recessDepth = 0f)
        {
            Vector3 pL = Vector3.Lerp(b0, b1, uMin);
            Vector3 pR = Vector3.Lerp(b0, b1, uMax);

            AddOutwardQuad(b0 + Vector3.up * yBot, pL + Vector3.up * yBot, b0 + Vector3.up * yTop, pL + Vector3.up * yTop,
                outNorm, wallRect, Vector2.zero, Vector2.zero, seedPos, wallCol, bp, indices);
            AddOutwardQuad(pR + Vector3.up * yBot, b1 + Vector3.up * yBot, pR + Vector3.up * yTop, b1 + Vector3.up * yTop,
                outNorm, wallRect, Vector2.zero, Vector2.zero, seedPos, wallCol, bp, indices);
            if (panelBot > yBot + 0.02f)
            {
                AddOutwardQuad(pL + Vector3.up * yBot, pR + Vector3.up * yBot, pL + Vector3.up * panelBot, pR + Vector3.up * panelBot,
                    outNorm, wallRect, Vector2.zero, Vector2.zero, seedPos, wallCol, bp, indices);
            }
            if (yTop > panelTop + 0.02f)
            {
                AddOutwardQuad(pL + Vector3.up * panelTop, pR + Vector3.up * panelTop, pL + Vector3.up * yTop, pR + Vector3.up * yTop,
                    outNorm, wallRect, Vector2.zero, Vector2.zero, seedPos, wallCol, bp, indices);
            }

            Vector3 inset = -outNorm * recessDepth;
            AddOutwardQuad(
                pL + Vector3.up * panelBot + inset, pR + Vector3.up * panelBot + inset,
                pL + Vector3.up * panelTop + inset, pR + Vector3.up * panelTop + inset,
                outNorm, panelRect, Vector2.zero, Vector2.zero, seedPos, panelCol, bp, indices);

            if (recessDepth > 0.01f)
            {
                Vector3 edgeDir = (pR - pL).normalized;
                // Left & right jambs + sill + soffit
                AddOutwardQuad(pL + Vector3.up * panelBot, pL + Vector3.up * panelBot + inset, pL + Vector3.up * panelTop, pL + Vector3.up * panelTop + inset,
                    edgeDir, wallRect, Vector2.zero, Vector2.zero, seedPos, wallCol, bp, indices);
                AddOutwardQuad(pR + Vector3.up * panelBot + inset, pR + Vector3.up * panelBot, pR + Vector3.up * panelTop + inset, pR + Vector3.up * panelTop,
                    -edgeDir, wallRect, Vector2.zero, Vector2.zero, seedPos, wallCol, bp, indices);
                AddOutwardQuad(pL + Vector3.up * panelBot, pR + Vector3.up * panelBot, pL + Vector3.up * panelBot + inset, pR + Vector3.up * panelBot + inset,
                    Vector3.up, wallRect, Vector2.zero, Vector2.zero, seedPos, wallCol, bp, indices);
                AddOutwardQuad(pL + Vector3.up * panelTop + inset, pR + Vector3.up * panelTop + inset, pL + Vector3.up * panelTop, pR + Vector3.up * panelTop,
                    Vector3.down, wallRect, Vector2.zero, Vector2.zero, seedPos, wallCol, bp, indices);
            }
        }

        private static void AddProjectingBox(
            Vector3 a, Vector3 b, float y0, float y1, float d0, float d1,
            Vector3 outNorm, Rect uvRect, Color col, Vector4 seedPos, MeshBlueprint bp, List<int> indices)
        {
            Vector3 edge = (b - a).normalized;
            Vector3 n0 = outNorm * d0;
            Vector3 n1 = outNorm * d1;
            Vector3 fBL = a + Vector3.up * y0 + n1, fBR = b + Vector3.up * y0 + n1;
            Vector3 fTL = a + Vector3.up * y1 + n1, fTR = b + Vector3.up * y1 + n1;
            Vector3 bBL = a + Vector3.up * y0 + n0, bBR = b + Vector3.up * y0 + n0;
            Vector3 bTL = a + Vector3.up * y1 + n0, bTR = b + Vector3.up * y1 + n0;

            AddOutwardQuad(fBL, fBR, fTL, fTR, outNorm, uvRect, Vector2.zero, Vector2.zero, seedPos, col, bp, indices);
            AddOutwardQuad(fTL, fTR, bTL, bTR, Vector3.up, uvRect, Vector2.zero, Vector2.zero, seedPos, col, bp, indices);
            AddOutwardQuad(bBL, bBR, fBL, fBR, Vector3.down, uvRect, Vector2.zero, Vector2.zero, seedPos, col, bp, indices);
            AddOutwardQuad(bBL, fBL, bTL, fTL, -edge, uvRect, Vector2.zero, Vector2.zero, seedPos, col, bp, indices);
            AddOutwardQuad(fBR, bBR, fTR, bTR, edge, uvRect, Vector2.zero, Vector2.zero, seedPos, col, bp, indices);
        }

        private static void AddSlopedAwning(
            Vector3 a, Vector3 b, float yBack, float yFront, float proj,
            Vector3 outNorm, Rect uvRect, Color col, Vector4 seedPos, MeshBlueprint bp, List<int> indices)
        {
            Vector3 f0 = a + outNorm * proj + Vector3.up * yFront;
            Vector3 f1 = b + outNorm * proj + Vector3.up * yFront;
            Vector3 k0 = a + Vector3.up * yBack;
            Vector3 k1 = b + Vector3.up * yBack;
            Vector3 slopeN = Vector3.Cross(f1 - f0, k0 - f0).normalized;
            if (slopeN.y < 0f) slopeN = -slopeN;

            // Top & underside of sloped awning + vertical front valance
            AddOutwardQuad(f0, f1, k0, k1, slopeN, uvRect, Vector2.zero, Vector2.zero, seedPos, col, bp, indices);
            AddOutwardQuad(k0, k1, f0, f1, -slopeN, uvRect, Vector2.zero, Vector2.zero, seedPos, col * 0.75f, bp, indices);
            AddOutwardQuad(f0 + Vector3.down * 0.16f, f1 + Vector3.down * 0.16f, f0, f1, outNorm, uvRect, Vector2.zero, Vector2.zero, seedPos, col, bp, indices);
        }

        public static void AddOutwardQuad(
            Vector3 bl, Vector3 br, Vector3 tl, Vector3 tr,
            Vector3 normal, Rect uvRect,
            Vector2 facMin, Vector2 facMax, Vector4 seedPos, Color color,
            MeshBlueprint bp, List<int> indices)
        {
            int baseIdx = bp.Vertices.Count;
            bp.Vertices.Add(bl); bp.Vertices.Add(br); bp.Vertices.Add(tl); bp.Vertices.Add(tr);
            bp.Normals.Add(normal); bp.Normals.Add(normal); bp.Normals.Add(normal); bp.Normals.Add(normal);

            bp.Uvs.Add(new Vector2(uvRect.xMin, uvRect.yMin));
            bp.Uvs.Add(new Vector2(uvRect.xMax, uvRect.yMin));
            bp.Uvs.Add(new Vector2(uvRect.xMin, uvRect.yMax));
            bp.Uvs.Add(new Vector2(uvRect.xMax, uvRect.yMax));

            bp.Uv1.Add(new Vector2(facMin.x, facMin.y));
            bp.Uv1.Add(new Vector2(facMax.x, facMin.y));
            bp.Uv1.Add(new Vector2(facMin.x, facMax.y));
            bp.Uv1.Add(new Vector2(facMax.x, facMax.y));

            bp.Uv2.Add(seedPos); bp.Uv2.Add(seedPos); bp.Uv2.Add(seedPos); bp.Uv2.Add(seedPos);
            bp.Colors.Add(color); bp.Colors.Add(color); bp.Colors.Add(color); bp.Colors.Add(color);

            indices.Add(baseIdx + 0); indices.Add(baseIdx + 2); indices.Add(baseIdx + 1);
            indices.Add(baseIdx + 2); indices.Add(baseIdx + 3); indices.Add(baseIdx + 1);
        }

        public static void AddOutwardTriangle(
            Vector3 a, Vector3 b, Vector3 c,
            Rect uvRect, Color color, Vector4 seedPos,
            MeshBlueprint bp, List<int> indices)
        {
            Vector3 normal = Vector3.Cross(c - a, b - a).normalized;
            int baseIdx = bp.Vertices.Count;
            bp.Vertices.Add(a); bp.Vertices.Add(b); bp.Vertices.Add(c);
            bp.Normals.Add(normal); bp.Normals.Add(normal); bp.Normals.Add(normal);
            bp.Uvs.Add(new Vector2(uvRect.xMin, uvRect.yMin));
            bp.Uvs.Add(new Vector2(uvRect.xMax, uvRect.yMin));
            bp.Uvs.Add(new Vector2((uvRect.xMin + uvRect.xMax) * 0.5f, uvRect.yMax));
            bp.Uv1.Add(Vector2.zero); bp.Uv1.Add(Vector2.zero); bp.Uv1.Add(Vector2.zero);
            bp.Uv2.Add(seedPos); bp.Uv2.Add(seedPos); bp.Uv2.Add(seedPos);
            bp.Colors.Add(color); bp.Colors.Add(color); bp.Colors.Add(color);

            indices.Add(baseIdx + 0); indices.Add(baseIdx + 2); indices.Add(baseIdx + 1);
        }
    }
}
