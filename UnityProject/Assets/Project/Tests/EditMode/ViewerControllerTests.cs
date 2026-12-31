using System.Collections.Generic;
using NUnit.Framework;
using Project.RoadNetwork;
using Project.Visualization.Camera;
using UnityEngine;

namespace Project.Tests.EditMode
{
    /// <summary>
    /// Deterministic EditMode tests for MinecraftViewerController:
    /// - Horizontal XZ fly movement regardless of pitch (Minecraft Creative/Spectator behavior)
    /// - Vertical Space/Shift movement & MinAltitude floor clamping
    /// - Exponential Spectator scroll speed adjustment & bounds
    /// - View presets (StreetLevel, Overview, TopDown) framing RoadNetworkData
    /// </summary>
    [TestFixture]
    public class ViewerControllerTests
    {
        private GameObject _camObj;
        private MinecraftViewerController _viewer;

        [SetUp]
        public void SetUp()
        {
            _camObj = new GameObject("TestViewerCamera");
            _camObj.AddComponent<Camera>();
            _viewer = _camObj.AddComponent<MinecraftViewerController>();
            _viewer.AutoFrameOnStart = false;
            _viewer.transform.position = new Vector3(0f, 50f, 0f);
        }

        [TearDown]
        public void TearDown()
        {
            if (_camObj != null)
            {
                Object.DestroyImmediate(_camObj);
            }
        }

        [Test]
        public void ForwardMovement_WhenPitchedDown60Deg_MovesStrictlyHorizontalXZ()
        {
            // Pitch down 60 degrees (mouseY < 0 increases pitch downward)
            _viewer.MouseSensitivity = 1f;
            _viewer.ApplyLookDelta(0f, -60f);
            Assert.AreEqual(60f, _viewer.Pitch, 0.1f);

            float startY = _viewer.transform.position.y;
            for (int i = 0; i < 30; i++)
            {
                _viewer.StepMovement(new Vector3(0f, 0f, 1f), sprint: false, dt: 1f / 30f);
            }

            Assert.AreEqual(startY, _viewer.transform.position.y, 0.001f,
                "Minecraft-style W movement must remain strictly horizontal on XZ even when looking down.");
            Assert.Greater(_viewer.transform.position.z, 10f,
                "Forward movement must advance along +Z when yaw is 0.");
        }

        [Test]
        public void VerticalMovement_UpAndDown_ClampsAtMinAltitude()
        {
            _viewer.MinAltitude = 1.5f;
            _viewer.transform.position = new Vector3(0f, 5f, 0f);

            // Fly straight up
            for (int i = 0; i < 20; i++)
            {
                _viewer.StepMovement(new Vector3(0f, 1f, 0f), sprint: false, dt: 1f / 30f);
            }
            Assert.Greater(_viewer.transform.position.y, 10f, "Space must fly straight upward.");

            // Fly straight down past ground -> must clamp at MinAltitude
            for (int i = 0; i < 120; i++)
            {
                _viewer.StepMovement(new Vector3(0f, -1f, 0f), sprint: true, dt: 1f / 30f);
            }
            Assert.AreEqual(1.5f, _viewer.transform.position.y, 0.001f,
                "Descending must clamp cleanly at MinAltitude so camera cannot go under roads.");
        }

        [Test]
        public void SpectatorScrollWheel_AdjustsFlySpeedWithinBounds()
        {
            _viewer.SetFlySpeed(24f);
            _viewer.ApplyScrollSpeed(0.5f);
            Assert.Greater(_viewer.FlySpeed, 24f, "Scrolling up must increase fly speed.");

            for (int i = 0; i < 25; i++) _viewer.ApplyScrollSpeed(1f);
            Assert.AreEqual(_viewer.MaxFlySpeed, _viewer.FlySpeed, 0.01f, "FlySpeed must clamp at MaxFlySpeed.");

            for (int i = 0; i < 40; i++) _viewer.ApplyScrollSpeed(-1f);
            Assert.AreEqual(_viewer.MinFlySpeed, _viewer.FlySpeed, 0.01f, "FlySpeed must clamp at MinFlySpeed.");
        }

        [Test]
        public void Presets_FrameNetworkData_CorrectHeightsAndPitches()
        {
            var net = new RoadNetworkData();
            net.Metadata.BoundingBoxLocal = new Bounds(new Vector3(100f, 0f, 200f), new Vector3(160f, 0f, 160f));
            net.Lanes.Add(new CanonicalLane
            {
                LaneId = "L0",
                Centerline = new[] { new Vector3(90f, 0f, 190f), new Vector3(110f, 0f, 210f) },
                Length = 28.28f
            });

            _viewer.FrameNetworkData(net, ViewerPreset.Overview);
            Assert.Greater(_viewer.transform.position.y, 35f, "Overview must elevate camera well above street level.");
            Assert.Greater(_viewer.Pitch, 20f, "Overview must tilt downward toward map center.");

            _viewer.FrameNetworkData(net, ViewerPreset.TopDown);
            Assert.Greater(_viewer.transform.position.y, 90f, "TopDown must elevate high above network.");
            Assert.AreEqual(85f, _viewer.Pitch, 0.5f, "TopDown pitch should look nearly straight down.");

            _viewer.FrameNetworkData(net, ViewerPreset.StreetLevel);
            Assert.AreEqual(2.2f, _viewer.transform.position.y, 0.05f, "StreetLevel must sit at human/driver eye height.");
        }

        [Test]
        public void FrameNetworkData_WithFarOverpassOutlierWay_StillCentersNearOrigin()
        {
            var net = new RoadNetworkData();
            net.Metadata.RadiusMeters = 500f;
            // Raw BoundingBoxLocal dragged 6km away by an outlier highway way
            net.Metadata.BoundingBoxLocal = new Bounds(new Vector3(3000f, 0f, 2000f), new Vector3(6500f, 0f, 4500f));
            net.Lanes.Add(new CanonicalLane
            {
                LaneId = "L_outlier",
                Centerline = new[] { new Vector3(5800f, 0f, 3900f), new Vector3(6000f, 0f, 4000f) },
                Length = 223f
            });
            net.Lanes.Add(new CanonicalLane
            {
                LaneId = "L_center",
                Centerline = new[] { new Vector3(-20f, 0f, -10f), new Vector3(20f, 0f, 10f) },
                Length = 44.7f
            });

            _viewer.FrameNetworkData(net, ViewerPreset.Overview);
            Assert.Less(Mathf.Abs(_viewer.transform.position.x), 80f, "Overview X must stay near requested origin, not dragged by outlier ways.");
            Assert.Less(Mathf.Abs(_viewer.transform.position.z), 200f, "Overview Z must stay near requested origin.");
            Assert.LessOrEqual(_viewer.transform.position.y, 100f, "Overview height must stay close enough to see city & vehicles clearly.");

            _viewer.FrameNetworkData(net, ViewerPreset.StreetLevel);
            Assert.Less(Mathf.Abs(_viewer.transform.position.x), 50f, "StreetLevel must pick a lane near map center, not the 6km outlier.");
        }
    }
}
