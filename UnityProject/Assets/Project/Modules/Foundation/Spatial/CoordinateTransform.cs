using System;
using UnityEngine;

namespace Project.Foundation.Spatial
{
    /// <summary>
    /// High-precision coordinate transformation between WGS84 (EPSG:4326) and Unity local metric space.
    /// Utilizes scaled Web Mercator (EPSG:3857) normalized by cos(OriginLatitude) to preserve true ground meters.
    /// All geodetic offsets are computed in double precision (64-bit IEEE 754) before casting to float,
    /// eliminating the 0.5m - 1.0m vertex jitter present in naive float Mercator implementations.
    /// </summary>
    [Serializable]
    public class CoordinateTransform
    {
        public const double EarthRadius = 6378137.0; // WGS84 semi-major axis in meters
        private const double DegToRad = Math.PI / 180.0;
        private const double RadToDeg = 180.0 / Math.PI;

        [SerializeField] private double _originLat;
        [SerializeField] private double _originLon;
        [SerializeField] private double _originElevation;
        [SerializeField] private double _originMercX;
        [SerializeField] private double _originMercY;
        [SerializeField] private double _scaleCorrection; // cos(originLat)

        public double OriginLatitude => _originLat;
        public double OriginLongitude => _originLon;
        public double OriginElevation => _originElevation;
        public float ScaleCorrectionFactor => (float)_scaleCorrection;

        public CoordinateTransform(double originLat, double originLon, double originElevation = 0.0)
        {
            SetOrigin(originLat, originLon, originElevation);
        }

        public void SetOrigin(double originLat, double originLon, double originElevation = 0.0)
        {
            _originLat = originLat;
            _originLon = originLon;
            _originElevation = originElevation;

            _originMercX = LonToMercatorX(originLon);
            _originMercY = LatToMercatorY(originLat);

            // Web Mercator stretches by 1/cos(lat). To obtain true ground meters at origin,
            // multiply by cos(originLat).
            _scaleCorrection = Math.Cos(originLat * DegToRad);
            if (_scaleCorrection < 0.01) _scaleCorrection = 0.01; // Clamp near poles
        }

        /// <summary>
        /// Converts geodetic WGS84 coordinate (latitude, longitude, elevation) to Unity local metric coordinates.
        /// Left-handed Unity axes: +X = East, +Y = Elevation, +Z = North.
        /// </summary>
        public Vector3 Forward(double latitude, double longitude, double elevation = 0.0)
        {
            double mercX = LonToMercatorX(longitude);
            double mercY = LatToMercatorY(latitude);

            // Compute delta in 64-bit double precision
            double deltaX = mercX - _originMercX;
            double deltaY = mercY - _originMercY;

            // Apply conformal scale correction to match real ground meters
            float localX = (float)(deltaX * _scaleCorrection);
            float localZ = (float)(deltaY * _scaleCorrection);
            float localY = (float)(elevation - _originElevation);

            return new Vector3(localX, localY, localZ);
        }

        /// <summary>
        /// Converts Unity local position back to geodetic WGS84 (latitude, longitude).
        /// </summary>
        public void Inverse(Vector3 localPos, out double latitude, out double longitude)
        {
            double deltaX = localPos.x / _scaleCorrection;
            double deltaY = localPos.z / _scaleCorrection;

            double mercX = _originMercX + deltaX;
            double mercY = _originMercY + deltaY;

            longitude = MercatorXToLon(mercX);
            latitude = MercatorYToLat(mercY);
        }

        public static double LonToMercatorX(double lon)
        {
            return EarthRadius * (lon * DegToRad);
        }

        public static double LatToMercatorY(double lat)
        {
            // Clamp to avoid infinite values at poles [-85.05112878, +85.05112878]
            lat = Math.Max(-85.05112878, Math.Min(85.05112878, lat));
            double phi = lat * DegToRad;
            return EarthRadius * Math.Log(Math.Tan(Math.PI * 0.25 + phi * 0.5));
        }

        public static double MercatorXToLon(double x)
        {
            return (x / EarthRadius) * RadToDeg;
        }

        public static double MercatorYToLat(double y)
        {
            double phi = 2.0 * Math.Atan(Math.Exp(y / EarthRadius)) - Math.PI * 0.5;
            return phi * RadToDeg;
        }

        /// <summary>
        /// Calculates great-circle Haversine distance between two WGS84 points in meters.
        /// </summary>
        public static double HaversineDistanceMeters(double lat1, double lon1, double lat2, double lon2)
        {
            double dLat = (lat2 - lat1) * DegToRad;
            double dLon = (lon2 - lon1) * DegToRad;

            double a = Math.Sin(dLat * 0.5) * Math.Sin(dLat * 0.5) +
                       Math.Cos(lat1 * DegToRad) * Math.Cos(lat2 * DegToRad) *
                       Math.Sin(dLon * 0.5) * Math.Sin(dLon * 0.5);

            double c = 2.0 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1.0 - a));
            return EarthRadius * c;
        }
    }
}
