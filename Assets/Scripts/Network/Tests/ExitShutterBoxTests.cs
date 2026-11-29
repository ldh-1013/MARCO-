using System.Reflection;
using Marco.Network.Escape;
using NUnit.Framework;
using UnityEngine;

namespace Marco.Network.Tests
{
    // [11-29 V93] 기획서 10.5 탈출 판정: the box outside the shutter (as wide and tall as the opening, 2.0 m deep). The values are the
    // measured openings of IndoorPool_v1_2 (ExitShutterSceneBuilder log): exit 1 x 52.093..57.907, height 4.834, wall z 62.15 ± 0.175,
    // outward +z; main gate x 20.248..25.752, height 4.133, wall z −0.15 ± 0.175, outward −z. Player positions are capsule centres
    // (≈ 1.05 m above the floor).
    public class ExitShutterBoxTests
    {
        private const float Depth = 2f;   // NetworkRound interactRange
        private GameObject staff, main;
        private ExitShutter staffShutter, mainShutter;

        [SetUp]
        public void SetUp()
        {
            staffShutter = Make(out staff, new Vector3(55f, 0f, 62.325f), Vector3.forward, 5.815f, 4.834f);
            mainShutter = Make(out main, new Vector3(23f, 0f, -.325f), Vector3.back, 5.505f, 4.133f);
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(staff);
            Object.DestroyImmediate(main);
        }

        private static ExitShutter Make(out GameObject go, Vector3 origin, Vector3 outward, float width, float height)
        {
            go = new GameObject("exit");
            var shutter = go.AddComponent<ExitShutter>();
            Set(shutter, "boxOrigin", origin);
            Set(shutter, "outward", outward);
            Set(shutter, "width", width);
            Set(shutter, "height", height);
            return shutter;
        }

        private static void Set(object target, string field, object value) =>
            typeof(ExitShutter).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance).SetValue(target, value);

        [Test]
        public void InsideTheBox_Accepted()
        {
            Assert.IsTrue(staffShutter.Contains(new Vector3(55f, 1.05f, 63.3f), Depth));
            Assert.IsTrue(mainShutter.Contains(new Vector3(23f, 1.05f, -1.3f), Depth));
            Assert.IsTrue(staffShutter.Contains(new Vector3(52.2f, 1.05f, 64.3f), Depth), "near a side and the far end");
        }

        [Test]
        public void OldBoxPointInsideTheBuilding_Refused()
        {
            // the old ExitView points (55, 1.5, 61) · (23, 1.5, 1) and the old 2.0 m radius around them
            Assert.IsFalse(staffShutter.Contains(new Vector3(55f, 1.5f, 61f), Depth));
            Assert.IsFalse(mainShutter.Contains(new Vector3(23f, 1.5f, 1f), Depth));
            Assert.IsFalse(staffShutter.Contains(new Vector3(55f, 1.05f, 62.15f), Depth), "standing in the doorway (wall plane)");
            Assert.IsFalse(mainShutter.Contains(new Vector3(23f, 1.05f, -.15f), Depth), "standing in the doorway (wall plane)");
        }

        [Test]
        public void BeyondDepthWidthOrHeight_Refused()
        {
            Assert.IsFalse(staffShutter.Contains(new Vector3(55f, 1.05f, 62.325f + Depth + .01f), Depth), "deeper than 2.0 m");
            Assert.IsFalse(mainShutter.Contains(new Vector3(23f, 1.05f, -.325f - Depth - .01f), Depth), "deeper than 2.0 m");
            Assert.IsFalse(staffShutter.Contains(new Vector3(57.95f, 1.05f, 63.3f), Depth), "outside the opening's width");
            Assert.IsFalse(mainShutter.Contains(new Vector3(20.2f, 1.05f, -1.3f), Depth), "outside the opening's width");
            Assert.IsFalse(staffShutter.Contains(new Vector3(55f, 4.9f, 63.3f), Depth), "above the opening");
            Assert.IsFalse(mainShutter.Contains(new Vector3(23f, -.1f, -1.3f), Depth), "below the floor");
        }

        [Test]
        public void BoxCentre_IsInside()
        {
            Assert.IsTrue(staffShutter.Contains(staffShutter.BoxCentre(Depth, 1.5f), Depth));
            Assert.IsTrue(mainShutter.Contains(mainShutter.BoxCentre(Depth, 1.5f), Depth));
            Assert.AreEqual(63.325f, staffShutter.BoxCentre(Depth, 1.5f).z, 1e-4f);
            Assert.AreEqual(-1.325f, mainShutter.BoxCentre(Depth, 1.5f).z, 1e-4f);
        }
    }
}
