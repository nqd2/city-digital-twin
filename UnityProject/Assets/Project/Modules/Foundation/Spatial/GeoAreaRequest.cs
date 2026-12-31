using System;

namespace Project.Foundation.Spatial
{
    /// <summary>
    /// Input request parameters defining a geographic region for map import.
    /// </summary>
    [Serializable]
    public struct GeoAreaRequest : IEquatable<GeoAreaRequest>
    {
        /// <summary>
        /// Latitude in decimal degrees [-90.0, +90.0].
        /// </summary>
        public double Latitude;

        /// <summary>
        /// Longitude in decimal degrees [-180.0, +180.0].
        /// </summary>
        public double Longitude;

        /// <summary>
        /// Extent radius in meters around the center point (> 0.0, typically 200m - 5000m).
        /// </summary>
        public float RadiusMeters;

        /// <summary>
        /// Whether building footprints should be downloaded and parsed.
        /// </summary>
        public bool IncludeBuildings;

        /// <summary>
        /// Whether trees, street furniture, and vegetation should be included.
        /// </summary>
        public bool IncludeVegetation;

        /// <summary>
        /// Identifier for regional road classification profile (e.g. "DE_Urban", "US_Default").
        /// </summary>
        public string ProfileId;

        /// <summary>
        /// If true, bypasses local disk cache and forces a live network download.
        /// </summary>
        public bool ForceRefresh;

        /// <summary>
        /// Optional width multiplier applied to inferred road widths (default 1.0).
        /// </summary>
        public float RoadWidthScale;

        public GeoAreaRequest(double latitude, double longitude, float radiusMeters,
            bool includeBuildings = false, bool includeVegetation = false, string profileId = "Default", bool forceRefresh = false,
            float roadWidthScale = 1.0f)
        {
            Latitude = latitude;
            Longitude = longitude;
            RadiusMeters = radiusMeters;
            IncludeBuildings = includeBuildings;
            IncludeVegetation = includeVegetation;
            ProfileId = profileId ?? "Default";
            ForceRefresh = forceRefresh;
            RoadWidthScale = roadWidthScale > 0.01f ? roadWidthScale : 1.0f;
        }

        public void Validate()
        {
            if (double.IsNaN(Latitude) || Latitude < -90.0 || Latitude > 90.0)
            {
                throw new ArgumentOutOfRangeException(nameof(Latitude),
                    $"Latitude must be between -90.0 and +90.0. Received: {Latitude}");
            }

            if (double.IsNaN(Longitude) || Longitude < -180.0 || Longitude > 180.0)
            {
                throw new ArgumentOutOfRangeException(nameof(Longitude),
                    $"Longitude must be between -180.0 and +180.0. Received: {Longitude}");
            }

            if (float.IsNaN(RadiusMeters) || RadiusMeters <= 0.0f)
            {
                throw new ArgumentOutOfRangeException(nameof(RadiusMeters),
                    $"RadiusMeters must be strictly positive. Received: {RadiusMeters}");
            }
        }

        public bool Equals(GeoAreaRequest other)
        {
            return Math.Abs(Latitude - other.Latitude) < 1e-6 &&
                   Math.Abs(Longitude - other.Longitude) < 1e-6 &&
                   Math.Abs(RadiusMeters - other.RadiusMeters) < 0.1f &&
                   IncludeBuildings == other.IncludeBuildings &&
                   IncludeVegetation == other.IncludeVegetation &&
                   string.Equals(ProfileId, other.ProfileId, StringComparison.OrdinalIgnoreCase);
        }

        public override bool Equals(object obj)
        {
            return obj is GeoAreaRequest other && Equals(other);
        }

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = 17;
                hash = hash * 31 + Latitude.GetHashCode();
                hash = hash * 31 + Longitude.GetHashCode();
                hash = hash * 31 + RadiusMeters.GetHashCode();
                hash = hash * 31 + IncludeBuildings.GetHashCode();
                hash = hash * 31 + IncludeVegetation.GetHashCode();
                hash = hash * 31 + (ProfileId != null ? ProfileId.GetHashCode() : 0);
                return hash;
            }
        }

        public override string ToString()
        {
            return $"GeoAreaRequest(Lat={Latitude:F6}, Lon={Longitude:F6}, Radius={RadiusMeters:F0}m, Buildings={IncludeBuildings})";
        }
    }
}
