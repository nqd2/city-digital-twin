using UnityEngine;

namespace Project.Configuration.Hanoi
{
    /// <summary>
    /// UV trim-sheet atlas layout mirroring Blender/scripts/hanoi_trim.py for T_HanoiTrim.png (2048x2048).
    /// Provides exact UV rects (with 3px inset to prevent mipmap bleeding) and vertex color encoding
    /// (RGB = sRGB base color, A = 1.0 for shader per-house tintable regions).
    /// </summary>
    internal static class HanoiTrimRegions
    {
        public const float AtlasSize = 2048f;
        public const float InsetPx = 3f;

        public enum Region
        {
            Plaster,
            FoldGate,
            WoodDoor,
            Interior,
            Roof,
            Rooftop,
            Cornice,
            Shutter,
            GlassWin,
            Tile,
            Corrugated,
            Roller,
            Shop,
            Rail,
            RailBal,
            RailCage,
            Metal,
            Dark,
            SignA,
            SignB,
            Concrete,
            GridResLoggia,
            GridStripe,
            GridPunched,
            GridCurtain
        }

        public static Rect GetUvRect(Region region)
        {
            switch (region)
            {
                case Region.RailBal: return SubRect(Region.Rail, 0.0f, 0.625f, 1.0f, 1.0f);
                case Region.RailCage: return SubRect(Region.Rail, 0.0f, 0.0f, 1.0f, 0.625f);
            }

            GetCellBounds(region, out float cx0, out float cy0, out float cx1, out float cy1);
            float e = InsetPx / AtlasSize;
            float u0 = cx0 / 8f + e;
            float v0 = cy0 / 8f + e;
            float u1 = cx1 / 8f - e;
            float v1 = cy1 / 8f - e;
            return Rect.MinMaxRect(u0, v0, u1, v1);
        }

        private static Rect SubRect(Region parent, float s0, float t0, float s1, float t1)
        {
            Rect p = GetUvRect(parent);
            return Rect.MinMaxRect(
                Mathf.Lerp(p.xMin, p.xMax, s0),
                Mathf.Lerp(p.yMin, p.yMax, t0),
                Mathf.Lerp(p.xMin, p.xMax, s1),
                Mathf.Lerp(p.yMin, p.yMax, t1));
        }

        private static void GetCellBounds(Region r, out float cx0, out float cy0, out float cx1, out float cy1)
        {
            switch (r)
            {
                case Region.Plaster:       cx0 = 0f;    cy0 = 6f; cx1 = 2f;    cy1 = 8f; break;
                case Region.FoldGate:      cx0 = 2f;    cy0 = 6f; cx1 = 4f;    cy1 = 8f; break;
                case Region.WoodDoor:      cx0 = 0f;    cy0 = 4f; cx1 = 2f;    cy1 = 6f; break;
                case Region.Interior:      cx0 = 2f;    cy0 = 4f; cx1 = 3f;    cy1 = 5f; break;
                case Region.Roof:          cx0 = 3f;    cy0 = 4f; cx1 = 4f;    cy1 = 6f; break;
                case Region.Rooftop:       cx0 = 2f;    cy0 = 5f; cx1 = 3f;    cy1 = 6f; break;
                case Region.Cornice:       cx0 = 4f;    cy0 = 7f; cx1 = 8f;    cy1 = 8f; break;
                case Region.Shutter:       cx0 = 4f;    cy0 = 5f; cx1 = 6f;    cy1 = 7f; break;
                case Region.GlassWin:      cx0 = 6f;    cy0 = 5f; cx1 = 8f;    cy1 = 7f; break;
                case Region.Tile:          cx0 = 4f;    cy0 = 3f; cx1 = 6f;    cy1 = 5f; break;
                case Region.Corrugated:    cx0 = 6f;    cy0 = 3f; cx1 = 8f;    cy1 = 5f; break;
                case Region.Roller:        cx0 = 0f;    cy0 = 2f; cx1 = 2f;    cy1 = 4f; break;
                case Region.Shop:          cx0 = 2f;    cy0 = 2f; cx1 = 4f;    cy1 = 4f; break;
                case Region.Rail:          cx0 = 0f;    cy0 = 0f; cx1 = 2f;    cy1 = 2f; break;
                case Region.Metal:         cx0 = 2f;    cy0 = 1f; cx1 = 3f;    cy1 = 2f; break;
                case Region.Dark:          cx0 = 3f;    cy0 = 1f; cx1 = 4f;    cy1 = 2f; break;
                case Region.SignA:         cx0 = 4f;    cy0 = 2f; cx1 = 8f;    cy1 = 3f; break;
                case Region.SignB:         cx0 = 4f;    cy0 = 1f; cx1 = 8f;    cy1 = 2f; break;
                case Region.Concrete:      cx0 = 4f;    cy0 = 0f; cx1 = 7f;    cy1 = 1f; break;
                case Region.GridResLoggia: cx0 = 7.00f; cy0 = 0f; cx1 = 7.25f; cy1 = 1f; break;
                case Region.GridStripe:    cx0 = 7.25f; cy0 = 0f; cx1 = 7.50f; cy1 = 1f; break;
                case Region.GridPunched:   cx0 = 7.50f; cy0 = 0f; cx1 = 7.75f; cy1 = 1f; break;
                case Region.GridCurtain:   cx0 = 7.75f; cy0 = 0f; cx1 = 8.00f; cy1 = 1f; break;
                default:                   cx0 = 0f;    cy0 = 6f; cx1 = 2f;    cy1 = 8f; break;
            }
        }

        /// <summary>
        /// Returns sRGB vertex color for the region.
        /// Alpha = 1.0 means Hanoi/Building shader tints it with the per-house paint palette.
        /// Textured regions return white RGB so T_HanoiTrim is not darkened twice.
        /// </summary>
        public static Color GetVertexColor(Region region, Color? roofTint = null)
        {
            switch (region)
            {
                case Region.Plaster:       return new Color(1.0f, 1.0f, 1.0f, 1.0f);
                case Region.Cornice:       return new Color(0.97f, 0.96f, 0.93f, 1.0f);
                case Region.Roof:          return roofTint ?? new Color(0.62f, 0.17f, 0.11f, 0.0f);
                case Region.Rooftop:
                case Region.Concrete:
                case Region.FoldGate:
                case Region.WoodDoor:
                case Region.Interior:
                case Region.Shutter:
                case Region.GlassWin:
                case Region.Corrugated:
                case Region.Rail:
                case Region.RailBal:
                case Region.RailCage:
                case Region.SignA:
                case Region.SignB:
                    return new Color(1.0f, 1.0f, 1.0f, 0.0f);
                case Region.Roller:        return new Color(0.62f, 0.63f, 0.64f, 0.0f);
                case Region.Shop:          return new Color(0.20f, 0.16f, 0.14f, 0.0f);
                case Region.Tile:          return new Color(0.62f, 0.27f, 0.15f, 0.0f);
                case Region.Metal:         return new Color(0.78f, 0.78f, 0.80f, 0.0f);
                case Region.Dark:          return new Color(0.05f, 0.05f, 0.05f, 0.0f);
                case Region.GridResLoggia: return new Color(0.92f, 0.92f, 0.90f, 0.0f);
                case Region.GridStripe:    return new Color(0.80f, 0.80f, 0.78f, 0.0f);
                case Region.GridPunched:   return new Color(0.86f, 0.85f, 0.82f, 0.0f);
                case Region.GridCurtain:   return new Color(0.35f, 0.45f, 0.55f, 0.0f);
                default:                   return Color.white;
            }
        }
    }
}
