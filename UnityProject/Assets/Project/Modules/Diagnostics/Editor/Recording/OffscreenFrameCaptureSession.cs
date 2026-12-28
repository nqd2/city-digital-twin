using System;
using System.IO;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Project.Diagnostics.Editor.Recording
{
    /// <summary>Owns an offscreen render target and restores a borrowed camera on disposal.</summary>
    internal sealed class OffscreenFrameCaptureSession : IDisposable
    {
        private readonly GameObject temporaryCameraObject;
        private readonly CameraState originalState;
        private readonly Rect captureRect;
        private RenderTexture renderTarget;
        private Texture2D frameTexture;
        private byte[] rawBuffer;
        private bool disposed;

        internal Camera Camera { get; }

        // A missing scene camera creates a capture-only camera owned by the session.
        internal OffscreenFrameCaptureSession(Camera camera, string temporaryCameraName, int width, int height, int samples)
        {
            if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
            if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));

            captureRect = new Rect(0, 0, width, height);
            try
            {
                if (camera == null)
                {
                    temporaryCameraObject = new GameObject(temporaryCameraName);
                    camera = temporaryCameraObject.AddComponent<Camera>();
                }
                Camera = camera;
                originalState = new CameraState(camera);
                renderTarget = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
                renderTarget.antiAliasing = samples;
                renderTarget.Create();
                frameTexture = new Texture2D(width, height, TextureFormat.RGB24, false);
                camera.targetTexture = renderTarget;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        // Render after the caller has queued its scene draws. Either output may be omitted.
        internal void Capture(string pngPath, Stream rawRgb24 = null, Action<byte[], int, int> rawRgb24Overlay = null)
        {
            if (disposed) throw new ObjectDisposedException(nameof(OffscreenFrameCaptureSession));
            RenderTexture previous = RenderTexture.active;
            try
            {
                Camera.Render();
                RenderTexture.active = renderTarget;
                frameTexture.ReadPixels(captureRect, 0, 0);
                frameTexture.Apply(false, false);
            }
            finally
            {
                RenderTexture.active = previous;
            }

            if (rawRgb24 != null || rawRgb24Overlay != null)
            {
                var pixels = frameTexture.GetRawTextureData<byte>();
                rawBuffer ??= new byte[pixels.Length];
                pixels.CopyTo(rawBuffer);
                rawRgb24Overlay?.Invoke(rawBuffer, (int)captureRect.width, (int)captureRect.height);
                rawRgb24?.Write(rawBuffer, 0, rawBuffer.Length);
            }
            if (pngPath != null)
                File.WriteAllBytes(pngPath, frameTexture.EncodeToPNG());
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (temporaryCameraObject != null)
                Object.DestroyImmediate(temporaryCameraObject);
            else if (Camera != null)
                originalState.Restore(Camera);

            if (renderTarget != null)
            {
                if (RenderTexture.active == renderTarget) RenderTexture.active = null;
                renderTarget.Release();
                Object.DestroyImmediate(renderTarget);
            }
            if (frameTexture != null) Object.DestroyImmediate(frameTexture);
            rawBuffer = null;
        }

        private readonly struct CameraState
        {
            private readonly Vector3 position;
            private readonly Quaternion rotation;
            private readonly CameraClearFlags clearFlags;
            private readonly float fieldOfView;
            private readonly float nearClipPlane;
            private readonly float farClipPlane;
            private readonly RenderTexture targetTexture;

            internal CameraState(Camera camera)
            {
                position = camera.transform.position;
                rotation = camera.transform.rotation;
                clearFlags = camera.clearFlags;
                fieldOfView = camera.fieldOfView;
                nearClipPlane = camera.nearClipPlane;
                farClipPlane = camera.farClipPlane;
                targetTexture = camera.targetTexture;
            }

            internal void Restore(Camera camera)
            {
                camera.transform.SetPositionAndRotation(position, rotation);
                camera.clearFlags = clearFlags;
                camera.fieldOfView = fieldOfView;
                camera.nearClipPlane = nearClipPlane;
                camera.farClipPlane = farClipPlane;
                camera.targetTexture = targetTexture;
            }
        }
    }
}
