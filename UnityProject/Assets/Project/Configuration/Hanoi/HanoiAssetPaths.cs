namespace Project.Configuration.Hanoi
{
    /// <summary>
    /// Canonical asset folder paths and LOD screen-height thresholds for the Hanoi asset pack.
    /// Non-code assets under Assets/Project/Hanoi/ stay fixed across refactors.
    /// </summary>
    public static class HanoiAssetPaths
    {
        public const string HanoiRoot = "Assets/Project/Hanoi";
        public const string TexturesDir = HanoiRoot + "/Textures";
        public const string EnvTexturesDir = TexturesDir + "/Environment";
        public const string MaterialsDir = HanoiRoot + "/Materials";
        public const string LibraryDir = HanoiRoot + "/Library";
        public const string ModelsDir = LibraryDir + "/Models";
        public const string PrefabsDir = LibraryDir + "/Prefabs";
        public const string RenderingDir = HanoiRoot + "/Rendering";
        public const string LightingDir = HanoiRoot + "/Lighting";

        public const string HdriFileName = "HDRI_HanoiDay.hdr";
        public const string SkyMatPath = LightingDir + "/M_SkyHanoiDay.mat";
        public const string ProfilePath = LightingDir + "/VP_HanoiDay.asset";
        public const string LightingSettingsPath = LightingDir + "/LS_Hanoi.lighting";

        public static readonly float[] TubeLodHeights = { 0.28f, 0.08f, 0.008f };
        public static readonly float[] TowerLodHeights = { 0.05f, 0.002f };
    }
}
