using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Marco.Network.Round;
using NUnit.Framework;
using UnityEngine;

namespace Marco.Network.Tests
{
    // [12-09 V39-C] 서버 태그 재검증의 각도 지연 여유. 클라 판정(여유 0)은 예전과 같고, 서버만 거리 여유와 같은 0.8m를 각도에도 쓴다.
    // 값은 출시 씬(NetworkPool_v1_2)의 NetworkRound 직렬화 값에서 읽는다 — 테스트가 출시 값과 갈라지지 않게.
    public class TagConeRulesTests
    {
        private static float radius, tolerance, half;
        private static readonly Vector3 Forward = Vector3.forward;

        [OneTimeSetUp]
        public void ReadShippedValues()
        {
            string scene = File.ReadAllText(Path.Combine(Application.dataPath, "Scenes/Network/NetworkPool_v1_2.unity"));
            float Read(string name) => float.Parse(Regex.Match(scene, @"\n  " + name + @": ([0-9.]+)").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            radius = Read("tagBaseRadius") * Read("tagRangeMultiplier");
            tolerance = Read("tagServerTolerance");
            half = Read("tagHalfAngle");
            Assert.AreEqual(1.6f, radius, 1e-4f); Assert.AreEqual(.8f, tolerance, 1e-4f); Assert.AreEqual(45f, half, 1e-4f);
        }

        private static Vector3 At(float distance, float degrees) => Quaternion.Euler(0f, degrees, 0f) * Forward * distance;

        // The same two checks TryFindTagTarget applies after the wall test: 3D distance to the body surface and the cone.
        private static bool Client(Vector3 offset) => offset.magnitude <= radius && TagConeRules.WithinCone(Forward, offset, half, 0f);
        private static bool Server(Vector3 offset) => offset.magnitude <= radius + tolerance && TagConeRules.WithinCone(Forward, offset, half, tolerance);

        [Test]
        public void ClientPath_IsUnchanged_SixtyDegreesRejected()
        {
            Assert.IsFalse(Client(At(1.0f, 60f)));
            Assert.IsTrue(Client(At(1.0f, 44.9f)));
            Assert.IsFalse(Client(At(1.0f, 45.1f)));
            // slack 0 is exactly the old Vector3.Angle check, at every angle
            for (float a = -180f; a <= 180f; a += 2.5f)
                Assert.AreEqual(Vector3.Angle(Forward, At(1f, a)) <= half, TagConeRules.WithinCone(Forward, At(1f, a), half, 0f), $"angle {a}");
        }

        [Test]
        public void ServerPath_LatencyAllowance()
        {
            Assert.IsTrue(Server(At(1.5f, 60f)), "1.5 m, 60°: inside the allowance");
            Assert.IsFalse(Server(At(1.5f, 90f)), "1.5 m, 90°: beyond 45° + asin(0.8/1.5)");
            Assert.IsFalse(Server(At(1.0f, 120f)), "behind the Seeker (dot < 0)");
            Assert.IsFalse(Server(At(1.0f, 180f)), "straight behind");
            Assert.IsFalse(Server(At(2.45f, 0f)), "beyond the distance limit 1.6 + 0.8");
            Assert.IsTrue(Server(At(2.35f, 0f)));
        }

        // [12-09 V39-C 결정 ③] 의도된 동작: 수평 1.0m 옆 90° 대상은 서버 경로에서 통과, 클라 경로(여유 0)에서는 거절.
        // 근거: 술래 화면에서 ±45° 경계 위에 있던 대상이 옆 90°까지 가려면 이동 거리는 1.0 × sin 45° ≈ 0.71m — 서버 여유 0.8m 안이다.
        // 수평 약 1.13m(= 0.8 / sin 45°) 이내에서는 앞쪽 반구 전체를 서버가 받아들인다. 실제로는 클라이언트 1차 판정(±45°)이 요청을 거른다.
        [Test]
        public void SideNinetyAtOneMetre_ServerAccepts_ClientRejects()
        {
            Assert.IsTrue(Server(new Vector3(1f, 0f, 0f)), "server: inside the 0.8 m allowance (0.71 m < 0.8 m)");
            Assert.IsTrue(Server(new Vector3(-1f, 0f, 0f)), "the other side");
            Assert.IsFalse(Client(new Vector3(1f, 0f, 0f)), "client: outside ±45°");
            Assert.IsFalse(Server(At(1.0f, 90.5f)), "just behind the side line (dot < 0) stays rejected");
            Assert.AreEqual(1.1314f, tolerance / Mathf.Sin(half * Mathf.Deg2Rad), 1e-3f, "the distance up to which the whole front half is accepted");
        }

        [Test]
        public void ClientRejectsServerAccepts_OnlyBetween45AndTheLimit()
        {
            foreach (float d in new[] { .5f, 1f, 1.5f })   // inside the client radius, so only the angle differs
                for (float a = 0f; a <= 180f; a += .5f)
                {
                    bool client = Client(At(d, a)), server = Server(At(d, a));
                    Assert.IsFalse(client && !server, $"server stricter than client at {d} m {a}°");
                    if (!client && server)
                        Assert.That(a, Is.GreaterThan(half).And.LessThanOrEqualTo(TagConeRules.MaxAngle(d, half, tolerance) + .01f), $"{d} m {a}°");
                }
        }

        [Test]
        public void MaxAngleTable()
        {
            var table = new StringBuilder("server max angle:");
            foreach (float d in new[] { .5f, 1f, 1.5f, 2f, 2.4f })
            {
                float max = TagConeRules.MaxAngle(d, half, tolerance);
                table.Append($" {d:0.0}m={max:0.0}°");
                Assert.IsTrue(TagConeRules.WithinCone(Forward, At(d, max - .05f), half, tolerance), $"{d} m just inside");
                if (max < 90f) Assert.IsFalse(TagConeRules.WithinCone(Forward, At(d, max + .05f), half, tolerance), $"{d} m just outside");
            }
            TestContext.WriteLine(table.ToString());
            Assert.AreEqual(90f, TagConeRules.MaxAngle(.5f, half, tolerance), 1e-3f);
            Assert.AreEqual(90f, TagConeRules.MaxAngle(1f, half, tolerance), 1e-3f);
            Assert.AreEqual(77.23f, TagConeRules.MaxAngle(1.5f, half, tolerance), .05f);
            Assert.AreEqual(68.58f, TagConeRules.MaxAngle(2f, half, tolerance), .05f);
            Assert.AreEqual(64.47f, TagConeRules.MaxAngle(2.4f, half, tolerance), .05f);
        }

        [Test]
        public void WallBetween_StillBlocks_Furniture_DoesNot()
        {
            var partType = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("PoolV12Part")).FirstOrDefault(t => t != null);
            Assert.IsNotNull(partType, "PoolV12Part");
            var wall = GameObject.CreatePrimitive(PrimitiveType.Cube);
            var chair = GameObject.CreatePrimitive(PrimitiveType.Cube);
            try
            {
                wall.transform.position = new Vector3(0f, 1f, .7f); wall.transform.localScale = new Vector3(2f, 2f, .1f);
                partType.GetField("tagBlocker").SetValue(wall.AddComponent(partType), true);
                chair.transform.position = new Vector3(5f, 1f, .7f); chair.transform.localScale = new Vector3(2f, 2f, .1f);
                Physics.SyncTransforms();
                Assert.IsTrue(TagBlockRules.PathBlocked(new Vector3(0f, 1f, 0f), new Vector3(0f, 1f, 1.4f), null, null), "locker row / wall");
                Assert.IsFalse(TagBlockRules.PathBlocked(new Vector3(5f, 1f, 0f), new Vector3(5f, 1f, 1.4f), null, null), "furniture without a map part");
            }
            finally { UnityEngine.Object.DestroyImmediate(wall); UnityEngine.Object.DestroyImmediate(chair); }
        }

        [Test]
        public void ClientAndServer_CallTheSameFunction()
        {
            string round = File.ReadAllText(Path.Combine(Application.dataPath, "Scripts/Network/Round/NetworkRound.cs"));
            string interactor = File.ReadAllText(Path.Combine(Application.dataPath, "Scripts/Network/Player/PlayerInteractor.cs"));
            StringAssert.Contains("TryFindTagTarget(transform, round.TagRadius, out _)", interactor, "client: no slack");
            StringAssert.Contains("TryFindTagTarget(seeker, TagRadius + tagServerTolerance, out target, tagServerTolerance)", round, "server: the distance allowance reused");
            Assert.AreEqual(1, Regex.Matches(round, @"TagConeRules\.WithinCone\(forward, offset, tagHalfAngle, angleSlack\)").Count, "one cone check inside TryFindTagTarget");
        }
    }
}
