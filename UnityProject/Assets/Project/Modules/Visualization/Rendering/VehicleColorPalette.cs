using Project.Traffic;
using UnityEngine;

namespace Project.Visualization.Rendering
{
    /// <summary>
    /// Deterministic per-TripId Vietnamese urban vehicle paint and motorbike rider outfit palettes.
    /// Zero allocations; stable across frames, slot compactions, and streaming epoch swaps.
    /// </summary>
    public static class VehicleColorPalette
    {
        // Authentic Vietnamese motorbike body paint (Honda Wave/Vision/AirBlade/Lead/SH/Sirius)
        private static readonly Color[] MotorbikeBodyColors =
        {
            new Color(0.76f, 0.12f, 0.11f, 1f), // Wave Crimson Red
            new Color(0.11f, 0.12f, 0.14f, 1f), // Matte Black
            new Color(0.90f, 0.91f, 0.92f, 1f), // Pearl White
            new Color(0.14f, 0.24f, 0.52f, 1f), // Navy Blue
            new Color(0.68f, 0.71f, 0.75f, 1f), // Metallic Silver
            new Color(0.32f, 0.35f, 0.39f, 1f), // Titanium Grey
            new Color(0.10f, 0.42f, 0.28f, 1f), // Deep Emerald Green
            new Color(0.20f, 0.52f, 0.78f, 1f), // Sky / Cyan Blue
            new Color(0.50f, 0.11f, 0.16f, 1f), // Burgundy Wine
            new Color(0.66f, 0.52f, 0.28f, 1f), // Champagne Bronze
            new Color(0.88f, 0.68f, 0.12f, 1f), // Mustard Yellow
            new Color(0.86f, 0.36f, 0.10f, 1f), // Sport Orange
            new Color(0.46f, 0.68f, 0.62f, 1f), // Pastel Mint
            new Color(0.36f, 0.20f, 0.34f, 1f), // Dark Plum
        };

        // Authentic Vietnamese motorbike rider jackets, sun-hoodies (áo chống nắng), and ride-hailing uniforms
        private static readonly Color[] RiderJacketColors =
        {
            new Color(0.10f, 0.60f, 0.26f, 1f), // Grab Green
            new Color(0.92f, 0.76f, 0.10f, 1f), // Be Yellow
            new Color(0.90f, 0.34f, 0.14f, 1f), // ShopeeFood Orange
            new Color(0.12f, 0.68f, 0.74f, 1f), // Xanh SM / Cyan
            new Color(0.86f, 0.62f, 0.70f, 1f), // Áo chống nắng Pastel Pink
            new Color(0.68f, 0.62f, 0.82f, 1f), // Áo chống nắng Lavender
            new Color(0.54f, 0.76f, 0.88f, 1f), // Áo chống nắng Sky Blue
            new Color(0.62f, 0.82f, 0.72f, 1f), // Áo chống nắng Mint
            new Color(0.88f, 0.84f, 0.74f, 1f), // Cream / Beige Jacket
            new Color(0.90f, 0.92f, 0.95f, 1f), // White Office Shirt
            new Color(0.18f, 0.20f, 0.24f, 1f), // Charcoal Windbreaker
            new Color(0.16f, 0.24f, 0.42f, 1f), // Navy Hoodie
            new Color(0.34f, 0.42f, 0.26f, 1f), // Olive Green Jacket
            new Color(0.58f, 0.18f, 0.22f, 1f), // Maroon Sweater
            new Color(0.28f, 0.44f, 0.64f, 1f), // Denim Blue Shirt
            new Color(0.64f, 0.56f, 0.42f, 1f), // Khaki Coat
            new Color(0.76f, 0.24f, 0.20f, 1f), // Brick Red Jacket
            new Color(0.20f, 0.46f, 0.48f, 1f), // Teal Commuter Jacket
        };

        // Vietnamese half-face / 3/4 motorbike helmet colors
        private static readonly Color[] RiderHelmetColors =
        {
            new Color(0.12f, 0.13f, 0.16f, 1f), // Matte Black
            new Color(0.92f, 0.92f, 0.90f, 1f), // Glossy White
            new Color(0.74f, 0.14f, 0.14f, 1f), // Red
            new Color(0.14f, 0.22f, 0.44f, 1f), // Dark Navy
            new Color(0.10f, 0.56f, 0.26f, 1f), // Grab Green Helmet
            new Color(0.66f, 0.69f, 0.73f, 1f), // Silver Grey
            new Color(0.88f, 0.82f, 0.68f, 1f), // Pastel Cream
            new Color(0.92f, 0.74f, 0.12f, 1f), // Yellow Helmet
            new Color(0.36f, 0.62f, 0.80f, 1f), // Sky Blue
            new Color(0.48f, 0.14f, 0.20f, 1f), // Burgundy
        };

        // Authentic Vietnamese urban sedan paint (Vios, Accent, Mazda3, VF5/VF8, City, Civic, Taxi)
        private static readonly Color[] SedanBodyColors =
        {
            new Color(0.92f, 0.93f, 0.95f, 1f), // Pearl White
            new Color(0.76f, 0.79f, 0.83f, 1f), // Metallic Silver
            new Color(0.12f, 0.13f, 0.16f, 1f), // Obsidian Black
            new Color(0.32f, 0.35f, 0.40f, 1f), // Gunmetal Grey
            new Color(0.68f, 0.10f, 0.12f, 1f), // Mazda Soul Red
            new Color(0.13f, 0.23f, 0.46f, 1f), // Deep Navy Blue
            new Color(0.78f, 0.72f, 0.60f, 1f), // Champagne Beige
            new Color(0.14f, 0.64f, 0.70f, 1f), // Xanh SM Electric Cyan
            new Color(0.90f, 0.74f, 0.14f, 1f), // Urban Taxi Yellow
            new Color(0.14f, 0.36f, 0.26f, 1f), // Emerald Green
            new Color(0.46f, 0.30f, 0.20f, 1f), // Copper Brown
            new Color(0.48f, 0.64f, 0.78f, 1f), // Ice Steel Blue
        };

        // Urban cargo truck cab colors (Hyundai Porter, Kia K200/K250, Thaco)
        private static readonly Color[] TruckCabColors =
        {
            new Color(0.14f, 0.36f, 0.72f, 1f), // Hyundai Porter Blue
            new Color(0.90f, 0.91f, 0.93f, 1f), // Commercial White
            new Color(0.62f, 0.66f, 0.70f, 1f), // Utility Silver
            new Color(0.12f, 0.24f, 0.48f, 1f), // Deep Navy
            new Color(0.14f, 0.40f, 0.24f, 1f), // Forest Green
            new Color(0.72f, 0.16f, 0.14f, 1f), // Cargo Red
            new Color(0.88f, 0.66f, 0.12f, 1f), // Amber Yellow
        };

        // Hanoi city bus livery band colors (Transerco, VinBus, BRT, suburban routes)
        private static readonly Color[] BusLiveryColors =
        {
            new Color(0.96f, 0.78f, 0.10f, 1f), // Hanoi Transerco Yellow
            new Color(0.96f, 0.78f, 0.10f, 1f), // Weight Transerco Yellow higher (most common in Hanoi)
            new Color(0.12f, 0.62f, 0.34f, 1f), // VinBus Emerald Green
            new Color(0.92f, 0.46f, 0.10f, 1f), // Hanoi BRT Orange
            new Color(0.16f, 0.56f, 0.80f, 1f), // Electric / Suburban Sky Blue
            new Color(0.88f, 0.86f, 0.78f, 1f), // Warm Cream Accent
        };

        public static Color ResolveBodyColor(VehicleType type, uint tripId)
        {
            uint h = HashTrip(tripId, 0x9E3779B9u);
            switch (type)
            {
                case VehicleType.Motorbike:
                    return MotorbikeBodyColors[h % (uint)MotorbikeBodyColors.Length];
                case VehicleType.Car:
                    return SedanBodyColors[h % (uint)SedanBodyColors.Length];
                case VehicleType.Truck:
                    return TruckCabColors[h % (uint)TruckCabColors.Length];
                case VehicleType.Bus:
                    return BusLiveryColors[h % (uint)BusLiveryColors.Length];
                default:
                    return SedanBodyColors[h % (uint)SedanBodyColors.Length];
            }
        }

        public static Color ResolveRiderJacketColor(uint tripId)
        {
            uint h = HashTrip(tripId, 0x85EBCA6Bu);
            return RiderJacketColors[h % (uint)RiderJacketColors.Length];
        }

        public static Color ResolveRiderHelmetColor(uint tripId)
        {
            uint h = HashTrip(tripId, 0xC2B2AE35u);
            return RiderHelmetColors[h % (uint)RiderHelmetColors.Length];
        }

        public static Vector4 ToShaderColorVector(Color srgbColor, bool linearSpace)
        {
            Color c = linearSpace ? srgbColor.linear : srgbColor;
            return new Vector4(c.r, c.g, c.b, c.a);
        }

        private static uint HashTrip(uint tripId, uint salt)
        {
            uint x = tripId ^ salt;
            x ^= x >> 16;
            x *= 0x7FEB352Du;
            x ^= x >> 15;
            x *= 0x846CA68Bu;
            x ^= x >> 16;
            return x;
        }
    }
}
