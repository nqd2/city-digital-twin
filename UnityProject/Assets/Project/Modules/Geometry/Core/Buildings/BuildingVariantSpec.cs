using UnityEngine;

namespace Project.Geometry.Core.Buildings
{
    public enum BuildingStyleMode
    {
        HanoiHybrid = 0,
        HanoiProceduralOnly = 1,
        LegacySolidColors = 2
    }

    /// <summary>
    /// Pure immutable building variant descriptor decoupled from Unity MonoBehaviour / Project.Configuration.
    /// </summary>
    public readonly struct BuildingVariantSpec
    {
        public readonly int LibraryIndex;
        public readonly string VariantId;
        public readonly string Type;
        public readonly string Archetype;
        public readonly int Floors;
        public readonly float Frontage;
        public readonly float Depth;
        public readonly float Height;
        public readonly string Exposed;
        public readonly string Top;
        public readonly string RoofColor;
        public readonly string Ground;
        public readonly Vector2 DepthScale;

        public bool IsValid => !string.IsNullOrEmpty(VariantId);
        public bool ExposedLeft => Exposed != null && Exposed.Contains("L");
        public bool ExposedRight => Exposed != null && Exposed.Contains("R");

        public BuildingVariantSpec(
            int libraryIndex,
            string variantId,
            string type,
            string archetype,
            int floors,
            float frontage,
            float depth,
            float height,
            string exposed,
            string top,
            string roofColor,
            string ground,
            Vector2 depthScale)
        {
            LibraryIndex = libraryIndex;
            VariantId = variantId;
            Type = type;
            Archetype = archetype;
            Floors = floors;
            Frontage = frontage;
            Depth = depth;
            Height = height;
            Exposed = exposed ?? string.Empty;
            Top = top ?? string.Empty;
            RoofColor = roofColor ?? string.Empty;
            Ground = ground ?? string.Empty;
            DepthScale = depthScale;
        }
    }

    public enum TrimRegion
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

    /// <summary>
    /// City-agnostic UV trim-atlas provider contract consumed by Geometry.Core procedural building builders.
    /// </summary>
    public interface ITrimAtlasProvider
    {
        Rect GetUvRect(TrimRegion region);
        Color GetVertexColor(TrimRegion region, Color? roofTint = null);
    }
}
