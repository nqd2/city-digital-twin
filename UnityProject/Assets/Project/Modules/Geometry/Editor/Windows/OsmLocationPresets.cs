using System;

namespace Project.Geometry.Editor
{
    internal static class OsmLocationPresets
    {
        internal readonly struct LocationPreset
        {
            public readonly string Name;
            public readonly double Latitude;
            public readonly double Longitude;
            public readonly float Radius;

            public LocationPreset(string name, double lat, double lon, float radius)
            {
                Name = name;
                Latitude = lat;
                Longitude = lon;
                Radius = radius;
            }
        }

        private static readonly LocationPreset[] Presets = new[]
        {
            new LocationPreset("Custom Coordinates...", 20.996300, 105.808000, 400f),
            new LocationPreset("Hà Nội — Nguyễn Trãi (ĐH Khoa học Tự nhiên)", 20.996300, 105.808000, 400f),
            new LocationPreset("Hà Nội — Hồ Hoàn Kiếm", 21.028511, 105.854444, 500f),
            new LocationPreset("Hà Nội — Ngã Tư Sở (Nút giao nhiều tầng)", 21.003112, 105.820123, 600f),
            new LocationPreset("Hà Nội — ĐHBK Cổng Giải Phóng (Parabol)", 21.005099, 105.841615, 400f),
            new LocationPreset("Hà Nội — ĐHBK Cổng Trần Đại Nghĩa", 21.005029, 105.845510, 400f),
            new LocationPreset("Hà Nội — ĐHBK Cổng Đại Cồ Việt", 21.007471, 105.843570, 400f),
            new LocationPreset("TP. Hồ Chí Minh — Chợ Bến Thành / Vòng xoay", 10.772535, 106.698032, 500f),
            new LocationPreset("Đà Nẵng — Cầu Rồng", 16.061100, 108.223900, 500f),
            new LocationPreset("Paris — Arc de Triomphe (Roundabout)", 48.873792, 2.295028, 450f),
            new LocationPreset("Aachen — RWTH Campus (OSM2Unity Base)", 50.778800, 6.064500, 500f),
            new LocationPreset("Tokyo — Shibuya Crossing", 35.659500, 139.700500, 400f),
            new LocationPreset("New York — Times Square", 40.758000, -73.985500, 450f)
        };

        internal static string[] Names { get; } = Array.ConvertAll(Presets, preset => preset.Name);

        internal static bool TryGetFixedLocation(int index, out LocationPreset preset)
        {
            if (index > 0 && index < Presets.Length)
            {
                preset = Presets[index];
                return true;
            }

            preset = default;
            return false;
        }
    }
}
