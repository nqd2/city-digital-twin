using System;
using System.Collections.Generic;
using System.Globalization;

namespace Project.Map.Osm
{
    /// <summary>
    /// Stateless helpers for reading and parsing raw OpenStreetMap tag strings.
    /// </summary>
    public static class OsmTagReader
    {
        public static string ReadLocalizedName(Dictionary<string, string> tags, bool preferEnglish = false)
        {
            if (tags == null) return "";
            if (tags.TryGetValue("name", out string n) && !string.IsNullOrEmpty(n)) return n;

            if (preferEnglish)
            {
                if (tags.TryGetValue("name:en", out string nen) && !string.IsNullOrEmpty(nen)) return nen;
                if (tags.TryGetValue("name:vi", out string nvi) && !string.IsNullOrEmpty(nvi)) return nvi;
            }
            else
            {
                if (tags.TryGetValue("name:vi", out string nvi) && !string.IsNullOrEmpty(nvi)) return nvi;
                if (tags.TryGetValue("name:en", out string nen) && !string.IsNullOrEmpty(nen)) return nen;
            }

            return "";
        }

        public static bool HasTagEquals(Dictionary<string, string> tags, string key, string expected)
        {
            return tags != null
                && tags.TryGetValue(key, out string val)
                && val != null
                && val.Equals(expected, StringComparison.OrdinalIgnoreCase);
        }

        public static sbyte ParseLayer(Dictionary<string, string> tags, out bool isBridge, out bool isTunnel)
        {
            sbyte layer = 0;
            if (tags != null && tags.TryGetValue("layer", out string layerStr) && sbyte.TryParse(layerStr, out sbyte parsedLayer))
            {
                layer = parsedLayer;
            }

            isBridge = HasTagEquals(tags, "bridge", "yes");
            isTunnel = HasTagEquals(tags, "tunnel", "yes");

            if (isBridge && layer == 0) layer = 1;
            if (isTunnel && layer == 0) layer = -1;

            return layer;
        }

        public static double ParseDouble(string str)
        {
            if (string.IsNullOrEmpty(str)) return 0.0;
            return double.TryParse(str, NumberStyles.Float, CultureInfo.InvariantCulture, out double val) ? val : 0.0;
        }

        public static float ParseWidthValue(string str)
        {
            if (string.IsNullOrEmpty(str)) return 0.0f;
            str = str.Trim().ToLowerInvariant().Replace("m", "");
            return float.TryParse(str, NumberStyles.Float, CultureInfo.InvariantCulture, out float val) ? val : 0.0f;
        }

        public static float ParseSpeedValue(string str)
        {
            if (string.IsNullOrEmpty(str)) return 0.0f;
            str = str.Trim().ToLowerInvariant();

            if (str.EndsWith("mph"))
            {
                string num = str.Replace("mph", "").Trim();
                if (float.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out float mph))
                {
                    return (mph * 1.60934f) / 3.6f;
                }
            }

            str = str.Replace("km/h", "").Replace("kph", "").Trim();
            if (float.TryParse(str, NumberStyles.Float, CultureInfo.InvariantCulture, out float kmh))
            {
                return kmh / 3.6f;
            }

            return 0.0f;
        }
    }
}
