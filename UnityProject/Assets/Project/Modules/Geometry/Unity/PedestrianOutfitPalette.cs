using UnityEngine;

namespace Project.Geometry.Unity
{
    /// <summary>
    /// Deterministic Vietnamese everyday street-clothing palettes for PS2 pedestrians
    /// (shirts/jackets and pants/skirts), applied globally via MaterialPropertyBlock.
    /// </summary>
    public static class PedestrianOutfitPalette
    {
        private static readonly Color[] ShirtColors =
        {
            new Color(0.88f, 0.90f, 0.93f, 0.85f), // Crisp White Shirt
            new Color(0.56f, 0.76f, 0.90f, 0.88f), // Sky Blue Office Shirt
            new Color(0.14f, 0.24f, 0.46f, 0.88f), // Navy Polo
            new Color(0.76f, 0.20f, 0.20f, 0.88f), // Crimson Tee
            new Color(0.88f, 0.56f, 0.64f, 0.88f), // Pastel Pink Blouse / Sun Hoodie
            new Color(0.14f, 0.56f, 0.28f, 0.88f), // Emerald / Grab Jacket
            new Color(0.90f, 0.74f, 0.16f, 0.88f), // Warm Mustard / Be Yellow
            new Color(0.86f, 0.40f, 0.16f, 0.88f), // Burnt Orange
            new Color(0.66f, 0.60f, 0.82f, 0.88f), // Soft Lavender
            new Color(0.58f, 0.80f, 0.70f, 0.88f), // Mint Green
            new Color(0.84f, 0.78f, 0.66f, 0.85f), // Warm Cream / Beige
            new Color(0.20f, 0.22f, 0.26f, 0.85f), // Charcoal Jacket
            new Color(0.36f, 0.44f, 0.28f, 0.88f), // Olive Shirt
            new Color(0.54f, 0.16f, 0.24f, 0.88f), // Burgundy Cardigan
            new Color(0.16f, 0.54f, 0.58f, 0.88f), // Teal Hoodie
            new Color(0.30f, 0.46f, 0.68f, 0.88f), // Denim Chambray
            new Color(0.72f, 0.56f, 0.40f, 0.85f), // Camel Tan
            new Color(0.86f, 0.66f, 0.46f, 0.85f), // Peach Coral
        };

        private static readonly Color[] PantsColors =
        {
            new Color(0.16f, 0.18f, 0.22f, 0.82f), // Charcoal Trousers
            new Color(0.18f, 0.28f, 0.44f, 0.85f), // Classic Indigo Jeans
            new Color(0.32f, 0.46f, 0.64f, 0.82f), // Light Blue Denim
            new Color(0.64f, 0.56f, 0.44f, 0.82f), // Khaki Chinos
            new Color(0.12f, 0.13f, 0.15f, 0.85f), // Black Pants
            new Color(0.34f, 0.36f, 0.32f, 0.82f), // Olive Utility Pants
            new Color(0.46f, 0.36f, 0.28f, 0.82f), // Brown Trousers
            new Color(0.42f, 0.44f, 0.48f, 0.80f), // Slate Grey Slacks
        };

        public static void ResolveOutfit(uint seed, out Color shirtColor, out Color pantsColor)
        {
            uint h1 = MixHash(seed ^ 0x9E3779B9u);
            uint h2 = MixHash(seed ^ 0x85EBCA6Bu);
            shirtColor = ShirtColors[h1 % (uint)ShirtColors.Length];
            pantsColor = PantsColors[h2 % (uint)PantsColors.Length];
        }

        public static uint ComputeSeed(Vector3 worldPos, int roleId, string actorName)
        {
            unchecked
            {
                int qx = Mathf.RoundToInt(worldPos.x * 10f);
                int qz = Mathf.RoundToInt(worldPos.z * 10f);
                uint h = (uint)(qx * 73856093) ^ (uint)(qz * 19349663) ^ (uint)(roleId * 83492791);
                if (!string.IsNullOrEmpty(actorName))
                {
                    for (int i = 0; i < actorName.Length; i++)
                    {
                        h = (h * 16777619u) ^ actorName[i];
                    }
                }
                return MixHash(h);
            }
        }

        private static uint MixHash(uint x)
        {
            x ^= x >> 16;
            x *= 0x7FEB352Du;
            x ^= x >> 15;
            x *= 0x846CA68Bu;
            x ^= x >> 16;
            return x;
        }
    }
}
