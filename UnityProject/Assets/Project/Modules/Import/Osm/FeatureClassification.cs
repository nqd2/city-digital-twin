using System;
using System.Collections.Generic;
using System.Globalization;
using Project.Map.Osm;
using UnityEngine;

namespace Project.Import.Osm
{
    /// <summary>
    /// Lossless OSM feature classifier mapping every observed physical class to a dedicated
    /// <see cref="FeatureModelKind"/> and routing technical/unknown elements into <see cref="FeatureBatch.TechnicalLayer"/>.
    /// </summary>
    public static class FeatureClassification
    {
        public static ClassifiedFeature Classify(LosslessOsmFeatureRecord record)
        {
            if (record == null)
            {
                return new ClassifiedFeature
                {
                    Batch = FeatureBatch.TechnicalLayer,
                    ModelKind = FeatureModelKind.None,
                    RepresentationKind = FeatureRepresentationKind.SkippedNonFeature,
                    Reason = "Null feature record"
                };
            }

            bool hasTags = record.Tags != null && record.Tags.Length > 0;
            bool isLinearOrArea = record.GeometryKind == LosslessGeometryKind.Line ||
                                  record.GeometryKind == LosslessGeometryKind.Polygon ||
                                  record.GeometryKind == LosslessGeometryKind.MultiPolygon;

            var result = new ClassifiedFeature
            {
                OsmKind = record.Kind,
                OsmId = record.OsmId,
                Version = record.Version,
                ParentKind = record.ParentKind,
                ParentOsmId = record.ParentOsmId,
                IsLinearOrArea = isLinearOrArea,
                Layer = record.Layer,
                PartIndex = record.PartIndex,
                Rings = record.Rings ?? Array.Empty<Vector3[]>(),
                RingRoles = record.RingRoles ?? Array.Empty<byte>()
            };

            if (!hasTags)
            {
                result.Batch = FeatureBatch.TechnicalLayer;
                result.ModelKind = FeatureModelKind.None;
                result.RepresentationKind = FeatureRepresentationKind.SkippedNonFeature;
                result.Reason = "Untagged node/way-constituent or empty metadata record";
                return result;
            }

            var tags = FeatureTagRuleTable.BuildTagMap(record.Tags);
            result.RawTagKeys = FeatureTagRuleTable.BuildTagKeySummary(record.Tags);
            ExtractCommonAttributes(tags, result);

            return FeatureTagRuleTable.Classify(record, tags, result);
        }

        public static bool TryParseLengthMeters(string raw, out float meters)
        {
            meters = 0f;
            if (string.IsNullOrWhiteSpace(raw)) return false;

            string s = raw.Trim().ToLowerInvariant();
            float scale = 1f;

            if (s.EndsWith("km", StringComparison.Ordinal))
            {
                scale = 1000f;
                s = s.Substring(0, s.Length - 2).Trim();
            }
            else if (s.EndsWith("cm", StringComparison.Ordinal))
            {
                scale = 0.01f;
                s = s.Substring(0, s.Length - 2).Trim();
            }
            else if (s.EndsWith("mm", StringComparison.Ordinal))
            {
                scale = 0.001f;
                s = s.Substring(0, s.Length - 2).Trim();
            }
            else if (s.EndsWith("ft", StringComparison.Ordinal))
            {
                scale = 0.3048f;
                s = s.Substring(0, s.Length - 2).Trim();
            }
            else if (s.EndsWith("'", StringComparison.Ordinal))
            {
                scale = 0.3048f;
                s = s.Substring(0, s.Length - 1).Trim();
            }
            else if (s.EndsWith("m", StringComparison.Ordinal))
            {
                scale = 1f;
                s = s.Substring(0, s.Length - 1).Trim();
            }

            if (float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float val) &&
                !float.IsNaN(val) && !float.IsInfinity(val) && val > 0f)
            {
                meters = val * scale;
                return true;
            }

            return false;
        }

        public static bool TryParseSignedMeters(string raw, out float meters)
        {
            meters = 0f;
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string s = raw.Trim().ToLowerInvariant();
            float scale = 1f;
            if (s.EndsWith("ft", StringComparison.Ordinal))
            {
                scale = 0.3048f;
                s = s.Substring(0, s.Length - 2).Trim();
            }
            else if (s.EndsWith("m", StringComparison.Ordinal))
            {
                s = s.Substring(0, s.Length - 1).Trim();
            }

            if (float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float val) &&
                !float.IsNaN(val) && !float.IsInfinity(val))
            {
                meters = val * scale;
                return true;
            }
            return false;
        }

        public static bool TryParseOrientationDegrees(string raw, out float degrees)
        {
            degrees = 0f;
            if (string.IsNullOrWhiteSpace(raw)) return false;

            string s = raw.Trim().ToUpperInvariant();
            switch (s)
            {
                case "N": degrees = 0f; return true;
                case "NE": degrees = 45f; return true;
                case "E": degrees = 90f; return true;
                case "SE": degrees = 135f; return true;
                case "S": degrees = 180f; return true;
                case "SW": degrees = 225f; return true;
                case "W": degrees = 270f; return true;
                case "NW": degrees = 315f; return true;
            }

            if (float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float num) &&
                !float.IsNaN(num) && !float.IsInfinity(num))
            {
                degrees = ((num % 360f) + 360f) % 360f;
                return true;
            }
            return false;
        }

        private static void ExtractCommonAttributes(Dictionary<string, string> tags, ClassifiedFeature result)
        {
            if (TryParseLengthMeters(FeatureTagRuleTable.Get(tags, "height"), out float h))
            {
                result.ExplicitHeightMeters = h;
                result.HeightIsExplicit = true;
            }

            string widthRaw = FeatureTagRuleTable.Get(tags, "width");
            if (string.IsNullOrWhiteSpace(widthRaw)) widthRaw = FeatureTagRuleTable.Get(tags, "est_width");
            if (TryParseLengthMeters(widthRaw, out float w))
            {
                result.ExplicitWidthMeters = w;
                result.WidthIsExplicit = true;
            }

            string levelsRaw = FeatureTagRuleTable.Get(tags, "building:levels");
            if (!string.IsNullOrWhiteSpace(levelsRaw) &&
                float.TryParse(levelsRaw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float lv) &&
                !float.IsNaN(lv) && !float.IsInfinity(lv) && lv > 0f)
            {
                result.ExplicitLevels = lv;
                result.LevelsAreExplicit = true;
            }

            if (TryParseSignedMeters(FeatureTagRuleTable.Get(tags, "ele"), out float ele))
            {
                result.ElevationMeters = ele;
                result.ElevationIsExplicit = true;
            }

            string dirRaw = FeatureTagRuleTable.Get(tags, "traffic_sign:direction");
            if (string.IsNullOrWhiteSpace(dirRaw)) dirRaw = FeatureTagRuleTable.Get(tags, "direction");
            if (TryParseOrientationDegrees(dirRaw, out float deg))
            {
                result.OrientationDegrees = deg;
                result.HasOrientation = true;
            }

            string shelter = FeatureTagRuleTable.Get(tags, "shelter");
            string covered = FeatureTagRuleTable.Get(tags, "covered");
            string bench = FeatureTagRuleTable.Get(tags, "bench");
            string roof = FeatureTagRuleTable.Get(tags, "roof");
            result.HasShelter = FeatureTagRuleTable.IsTruthy(shelter) ||
                                FeatureTagRuleTable.IsTruthy(covered) ||
                                (FeatureTagRuleTable.IsTruthy(bench) && FeatureTagRuleTable.IsTruthy(roof));

            string colour = FeatureTagRuleTable.Get(tags, "colour");
            if (string.IsNullOrWhiteSpace(colour)) colour = FeatureTagRuleTable.Get(tags, "color");
            if (string.IsNullOrWhiteSpace(colour)) colour = FeatureTagRuleTable.Get(tags, "building:colour");
            result.ColorHexOrKey = colour ?? string.Empty;
        }
    }
}
