using System;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Project.Diagnostics.Editor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Project.Tests.EditMode
{
    public class DiagnosticsRecordingInfraTests
    {
        private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;

        private static Type RecordingType(string name) => typeof(TrafficBrainVideoRecorder).Assembly.GetType(
            "Project.Diagnostics.Editor.Recording." + name, throwOnError: true);

        [Test]
        public void OutputLayout_ResetsOnlyFramesAndCopiesMidShotPreview()
        {
            string folder = "DiagnosticsRecordingInfraTests_" + Guid.NewGuid().ToString("N");
            string expected = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "TestResults", folder));
            Type type = RecordingType("RecordingOutputLayout");
            object layout = Activator.CreateInstance(type, Instance, null, new object[] { folder, "frames" }, null);
            Assert.AreEqual(expected, type.GetProperty("OutputDirectory", Instance).GetValue(layout));
            string frames = Path.Combine(expected, "frames");
            Assert.AreEqual(frames, type.GetProperty("FramesDirectory", Instance).GetValue(layout));

            try
            {
                Directory.CreateDirectory(frames);
                string staleFrame = Path.Combine(frames, "stale.png");
                string report = Path.Combine(expected, "report.txt");
                File.WriteAllText(staleFrame, "stale");
                File.WriteAllText(report, "report");
                type.GetMethod("ResetFrames", Instance).Invoke(layout, null);
                Assert.IsTrue(Directory.Exists(frames));
                Assert.IsFalse(File.Exists(staleFrame));
                Assert.IsTrue(File.Exists(report));

                string frame = Path.Combine(frames, "frame_0015.png");
                File.WriteAllText(frame, "mid-shot");
                type.GetMethod("CopyMidShotPreview", Instance).Invoke(layout, new object[] { 1, 10 });
                Assert.AreEqual("mid-shot", File.ReadAllText(Path.Combine(expected, "preview_shot2.png")));
            }
            finally
            {
                if (Directory.Exists(expected)) Directory.Delete(expected, true);
            }
        }

        [Test]
        public void FrameCapture_DisposalRestoresBorrowedCameraAndReleasesTarget()
        {
            var go = new GameObject("RecordingInfraTestCamera");
            var target = new RenderTexture(16, 16, 0);
            try
            {
                Camera camera = go.AddComponent<Camera>();
                var position = new Vector3(1f, 2f, 3f);
                Quaternion rotation = Quaternion.Euler(10f, 20f, 30f);
                camera.transform.SetPositionAndRotation(position, rotation);
                camera.clearFlags = CameraClearFlags.Depth;
                camera.fieldOfView = 48f;
                camera.nearClipPlane = 1f;
                camera.farClipPlane = 333f;
                camera.targetTexture = target;

                RenderTexture offscreen;
                using (var capture = CreateCapture(camera))
                {
                    offscreen = camera.targetTexture;
                    Assert.AreNotSame(target, offscreen);
                    camera.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                    camera.clearFlags = CameraClearFlags.Skybox;
                    camera.fieldOfView = 60f;
                    camera.nearClipPlane = 0.1f;
                    camera.farClipPlane = 1000f;
                }

                Assert.IsTrue(offscreen == null, "Session target was not destroyed");
                Assert.AreSame(target, camera.targetTexture);
                Assert.AreEqual(position, camera.transform.position);
                Assert.That(Quaternion.Angle(rotation, camera.transform.rotation), Is.LessThan(0.01f));
                Assert.AreEqual(CameraClearFlags.Depth, camera.clearFlags);
                Assert.AreEqual(48f, camera.fieldOfView);
                Assert.AreEqual(1f, camera.nearClipPlane);
                Assert.AreEqual(333f, camera.farClipPlane);
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(target);
            }
        }

        [Test]
        public void FrameCapture_DisposalDestroysOwnedCameraAndCanBeRepeated()
        {
            var capture = CreateCapture(null);
            Camera camera;
            using (capture)
            {
                camera = (Camera)capture.GetType().GetProperty("Camera", Instance).GetValue(capture);
                Assert.IsTrue(camera != null);
            }
            capture.Dispose();
            Assert.IsTrue(camera == null, "Temporary camera was not destroyed");
        }

        [Test]
        public void DiagnosticsSources_DoNotContainPersonalWindowsPaths()
        {
            string directory = Path.Combine(Application.dataPath, "Project", "Modules", "Diagnostics", "Editor");
            var personalPath = new Regex(@"C:\\+Users\\+", RegexOptions.IgnoreCase);
            foreach (string file in Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
                Assert.IsFalse(personalPath.IsMatch(File.ReadAllText(file)), file);
        }

        private static IDisposable CreateCapture(Camera camera) => (IDisposable)Activator.CreateInstance(
            RecordingType("OffscreenFrameCaptureSession"), Instance, null,
            new object[] { camera, "RecordingInfraTestCamera", 16, 16, 1 }, null);
    }
}
