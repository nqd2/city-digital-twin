using System;

namespace Project.Diagnostics.Editor
{
    internal sealed class BrainVideoPresetConfig
    {
        internal int TargetVehicles { get; }
        internal string OutputFolder { get; }
        internal int WarmupTicks { get; }
        internal float DecisionIntervalSec { get; }
        internal string ScenePath { get; }
        internal bool BoulevardFocus { get; }
        internal float FocusRadiusMeters { get; }
        internal bool StrictBoundaryFlow { get; }
        internal uint? RandomSeedOverride { get; }
        internal bool UseMedianShot { get; }
        internal bool FullHd60 { get; }
        internal int Width => FullHd60 ? 1920 : 1280;
        internal int Height => FullHd60 ? 1080 : 720;
        internal int Fps => FullHd60 ? 60 : 30;
        internal float FixedDt => 1f / Fps;
        internal int RecordTicks => 18 * Fps;
        internal int HudInterval => Fps / 5;

        private BrainVideoPresetConfig(int targetVehicles, string outputFolder, int warmupTicks, float decisionIntervalSec,
            string scenePath = TrafficBrainVideoRecorder.BrainDemoScenePath, bool boulevardFocus = false, float focusRadiusMeters = 220f,
            bool strictBoundaryFlow = false, uint? randomSeedOverride = null, bool useMedianShot = false, bool fullHd60 = false)
        {
            TargetVehicles = targetVehicles;
            OutputFolder = outputFolder;
            WarmupTicks = warmupTicks;
            DecisionIntervalSec = decisionIntervalSec;
            ScenePath = scenePath;
            BoulevardFocus = boulevardFocus;
            FocusRadiusMeters = focusRadiusMeters;
            StrictBoundaryFlow = strictBoundaryFlow;
            RandomSeedOverride = randomSeedOverride;
            UseMedianShot = useMedianShot;
            FullHd60 = fullHd60;
        }

        internal static BrainVideoPresetConfig Standard() => new BrainVideoPresetConfig(160, "BrainDemo", 60, 0.05f);

        internal static BrainVideoPresetConfig Dense() => new BrainVideoPresetConfig(500, "BrainDemoDense", 90, 0.066f);

        internal static BrainVideoPresetConfig Boulevard() => new BrainVideoPresetConfig(260, "BrainDemoBoulevard", 150, 0.066f,
            TrafficBrainDemoSetup.BoulevardBrainDemoScenePath, boulevardFocus: true, focusRadiusMeters: 100f, strictBoundaryFlow: true);

        internal static BrainVideoPresetConfig RandomSlide()
        {
            uint seed = (uint)(DateTime.UtcNow.Ticks & 0x7FFFFFFF) | 1u;
            return new BrainVideoPresetConfig(520, "BrainDemoSlide", 90, 0.066f,
                TrafficBrainDemoSetup.BoulevardBrainDemoScenePath, boulevardFocus: true, focusRadiusMeters: 100f, randomSeedOverride: seed);
        }

        internal static BrainVideoPresetConfig NguyenTraiSlide(int count = TrafficBrainDemoSetup.NguyenTraiVehicleTarget,
            bool sweep = false, bool fullHd60 = false) => new BrainVideoPresetConfig(count,
                fullHd60 ? $"Density200m60/{count}" : sweep ? $"Density200m/{count}" : "BrainDemoRandom200m",
                0, 0.066f, TrafficBrainDemoSetup.BoulevardBrainDemoScenePath,
                focusRadiusMeters: TrafficBrainDemoSetup.NguyenTraiRadiusMeters, strictBoundaryFlow: true,
                useMedianShot: true, fullHd60: fullHd60);
    }
}
