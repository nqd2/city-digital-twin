using System;
using System.Globalization;
using System.IO;
using Project.Bootstrap;
using UnityEditor;
using UnityEngine;

namespace Project.Geometry.Editor
{
    /// <summary>
    /// Pure-C# Unity Editor tool and batchmode entrypoint baking Hanoi OSM PBF data directly into
    /// the CRC-verified offline chunk store under <c>Assets/StreamingAssets/HanoiMap</c>.
    /// </summary>
    public static class OfflineWorldBaker
    {
        public const float DefaultChunkSizeMeters = 256.0f;
        public const string DefaultStoreFolderName = "HanoiMap";
        public const string DefaultRelativeOsmPbf = "../TestData/OSM/hanoi.osm.pbf";

        [MenuItem("Tools/Hanoi Twin/Bake Offline Hanoi Map (From OSM PBF)")]
        public static void BakeFromOsmPbfMenu()
        {
            string unityProjectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string pbfPath = Path.GetFullPath(Path.Combine(unityProjectRoot, DefaultRelativeOsmPbf));
            if (!File.Exists(pbfPath))
            {
                pbfPath = EditorUtility.OpenFilePanel("Select OSM PBF (.osm.pbf)", "", "pbf");
                if (string.IsNullOrWhiteSpace(pbfPath) || !File.Exists(pbfPath)) return;
            }

            string outputDir = ResolveDefaultStoreOutputDirectory();
            OfflineBakeSummary summary = BakeFromPbfAndVerify(pbfPath, outputDir, DefaultChunkSizeMeters);
            Debug.Log(
                $"[OfflineWorldBaker] Baked snapshot '{summary.SnapshotId}' to {summary.OutputDirectory}: " +
                $"{summary.IndexedChunkCount} chunks ({summary.VerifiedChunkChecksumCount} CRC-verified), " +
                $"{summary.ElementCount} elements, {summary.TotalRoadSegments} segments, {summary.TotalLanes} lanes, " +
                $"{summary.TotalBuildings} buildings, pack={summary.PackSizeBytes} bytes.");
        }

        /// <summary>
        /// Unity <c>-batchmode -executeMethod Project.Geometry.Editor.OfflineWorldBaker.BakeHanoiBatchMode</c> entrypoint.
        /// Accepts optional CLI flags <c>-pbfInput &lt;path&gt;</c>, <c>-offlineOutput &lt;dir&gt;</c>, and <c>-chunkSize &lt;meters&gt;</c>.
        /// </summary>
        public static void BakeHanoiBatchMode()
        {
            string unityProjectRoot = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
            string defaultPbf = Path.GetFullPath(Path.Combine(unityProjectRoot, DefaultRelativeOsmPbf));
            string defaultOutput = ResolveDefaultStoreOutputDirectory();
            string[] args = Environment.GetCommandLineArgs();

            string pbfPath = ReadCliOption(args, "-pbfInput", defaultPbf);
            string outputDir = ReadCliOption(args, "-offlineOutput", defaultOutput);
            string chunkSizeRaw = ReadCliOption(args, "-chunkSize", null);

            float chunkSize = DefaultChunkSizeMeters;
            if (!string.IsNullOrWhiteSpace(chunkSizeRaw) &&
                float.TryParse(chunkSizeRaw, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsedSize) &&
                parsedSize > 1.0f)
            {
                chunkSize = parsedSize;
            }

            OfflineBakeSummary summary = BakeFromPbfAndVerify(pbfPath, outputDir, chunkSize);
            Debug.Log(
                $"[OfflineWorldBaker] Batchmode bake complete: snapshot={summary.SnapshotId}, " +
                $"chunks={summary.IndexedChunkCount}/{summary.VerifiedChunkChecksumCount}, " +
                $"bounds=[{summary.MinChunkX}..{summary.MaxChunkX}, {summary.MinChunkZ}..{summary.MaxChunkZ}], " +
                $"elements={summary.ElementCount}, segments={summary.TotalRoadSegments}, lanes={summary.TotalLanes}, " +
                $"packBytes={summary.PackSizeBytes}.");
        }

        public static OfflineBakeSummary BakeFromPbfAndVerify(
            string pbfInputPath,
            string outputStoreDirectory,
            float chunkSizeMeters = DefaultChunkSizeMeters)
        {
            OfflineBakeSummary summary = WorldStreamingManager.BakeOfflineStoreFromPbfFile(
                Path.GetFullPath(pbfInputPath),
                Path.GetFullPath(outputStoreDirectory),
                chunkSizeMeters: chunkSizeMeters);

            if (summary.VerifiedChunkChecksumCount != summary.IndexedChunkCount)
            {
                throw new InvalidDataException(
                    $"Offline bake checksum count mismatch: verified {summary.VerifiedChunkChecksumCount} of {summary.IndexedChunkCount} chunks.");
            }

            return summary;
        }

        public static OfflineBakeSummary BakeAndVerify(
            string projectedInputPath,
            string outputStoreDirectory,
            float chunkSizeMeters = DefaultChunkSizeMeters)
        {
            OfflineBakeSummary summary = WorldStreamingManager.BakeOfflineStoreFromProjectedFile(
                Path.GetFullPath(projectedInputPath),
                Path.GetFullPath(outputStoreDirectory),
                chunkSizeMeters);

            if (summary.VerifiedChunkChecksumCount != summary.IndexedChunkCount)
            {
                throw new InvalidDataException(
                    $"Offline bake checksum count mismatch: verified {summary.VerifiedChunkChecksumCount} of {summary.IndexedChunkCount} chunks.");
            }

            return summary;
        }

        public static string ResolveDefaultStoreOutputDirectory() =>
            Path.GetFullPath(Path.Combine(Application.streamingAssetsPath, DefaultStoreFolderName));

        private static string ReadCliOption(string[] args, string flag, string fallback)
        {
            if (args != null)
            {
                for (int i = 0; i < args.Length - 1; i++)
                {
                    if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(args[i + 1]))
                    {
                        return args[i + 1];
                    }
                }
            }

            return fallback;
        }
    }
}
