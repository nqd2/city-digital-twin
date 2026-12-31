using System.IO;
using UnityEngine;

namespace Project.Diagnostics.Editor.Recording
{
    internal sealed class RecordingOutputLayout
    {
        internal static string RepositoryRoot => Path.GetFullPath(Path.Combine(Application.dataPath, "..", ".."));

        internal static string ResolveOutputDirectory(string folderName) =>
            Path.Combine(RepositoryRoot, "TestResults", folderName);

        internal string OutputDirectory { get; }
        internal string FramesDirectory { get; }

        internal RecordingOutputLayout(string folderName, string framesFolderName = "frames")
        {
            OutputDirectory = ResolveOutputDirectory(folderName);
            FramesDirectory = Path.Combine(OutputDirectory, framesFolderName);
        }

        internal void ResetFrames()
        {
            if (Directory.Exists(FramesDirectory)) Directory.Delete(FramesDirectory, true);
            Directory.CreateDirectory(FramesDirectory);
        }

        internal string FramePath(int index) => Path.Combine(FramesDirectory, $"frame_{index:D04}.png");

        internal void CopyMidShotPreview(int shot, int shotLength) =>
            CopyPreviewFrame(shot, shot * shotLength + shotLength / 2);

        internal void CopyPreviewFrame(int shot, int frame)
        {
            string sourcePath = FramePath(frame);
            string destPath = Path.Combine(OutputDirectory, $"preview_shot{shot + 1}.png");
            if (File.Exists(sourcePath)) File.Copy(sourcePath, destPath, overwrite: true);
        }
    }
}
