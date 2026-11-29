using System;
using System.Collections.Generic;
using System.Linq;
using Marco.Network.Escape;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Marco.Network.Editor
{
    // [11-29 V93] One-time scene change for the exit shutters (the scenes are never edited as YAML):
    //   Unity.exe -batchmode -projectPath <repo> -executeMethod Marco.Network.Editor.ExitShutterSceneBuilder.Build -exitStage shutter|blocker
    // shutter (map IndoorPool_v1_2 · round NetworkPool_v1_2):
    //   - removes the placeholder red cubes (the ExitView renderers), the green floor pads (GamePoints/…/Exit_k/ExitMarker), the old
    //     raised leaf on exit 1 and the open double-door leaves on the main gate;
    //   - fits an Exterior_Shutter_3 instance to each measured opening (the map's own jambs and header stay; the prefab's frame is
    //     switched off so the frame is not doubled) and adds ExitShutter on the door;
    //   - adds the outside floor and walls (전실) beyond each opening — copies of the next room's floor part and wall part, so
    //     footstep surface, occlusion and tag rules are those of the room — and the exit surface on its far wall (#40A669, 16.2).
    // blocker (approval ③): the closed-shutter collider in each opening and the escape box (approval ②) on ExitShutter.
    // Every size is measured from the scene: opening = between the jambs, floor to header; wall thickness = the jamb's;
    // outside depth = the escape depth (NetworkRound interactRange, 2.0 m) + the player capsule's radius, so a player pressed
    // against the far wall is still inside the box.
    // vestibule (V93 후속): rebuilds the outside at that depth (the first build added the capsule skin too — 2.40 m).
    // art (V94): the map's own shutter models (Assets/Object/셔터2.fbx — "셔터2 (1)" at exit 1, "셔터2" at the main gate) become the
    //   exit shutters: the Exterior_Shutter_3 leaf and the ShutterBlocker box of V93 are removed, ExitShutter drives the model and its
    //   MeshCollider. The model is measured against the opening and any mismatch is logged (the escape box is not changed).
    // survey (V97, read only): logs the exit rings, the outside (전실) pieces, the floor under the doorway and the sky above the outside.
    // white (V97): removes the green exit rings (GamePoints/…/Exit_k/ExitRing_Visual) and the green exit surface quad, and rebuilds
    //   the outside as a closed tube exactly the opening's size (floor from the wall's inner face — no slot under the doorway —,
    //   two side walls and a far wall as tall as the opening, a ceiling at the opening's top) whose visuals ExitShutter turns into
    //   the exit glow (#E8E8E8, 16.2 환경 파문 색) when the gate opens. Colliders: floor, walls, ceiling — the inside is the same
    //   W × H × (escape depth + radius) as before, so the escape box and walking are unchanged.
    // whiteroom (V102): the outside's five surfaces (floor, two side walls, far wall, ceiling) take a plain white matte material —
    //   #E8E8E8 on the map's own lit surface shader (PoolV12/BlockoutSurface: shown only in voice light and flashes, with its fixed
    //   per-face shade, so corners read without any Light). No glow of their own (the V97 · V100 glow is gone).
    // albedo (V103): the white room's base colour is derived so that the brightest voice light gives the room exactly #E8E8E8 on
    //   screen: base = #E8E8E8 ÷ (voice light intensityMax × light colour × the shader's brightest face shade), all read at build time
    //   — intensityMax · worldLightColor from the player prefab's MicrophoneVisionController, the face shade "a + b" from the
    //   BlockoutSurface source ("shade=a+b*saturate(…)"). Gamma colour space, so the shader's product is the screen value. The clicker
    //   flash uses the same intensityMax × envelope (≤ 1), so it stays at or under #E8E8E8 too.
    // The stages run once, in order; shutter · blocker · vestibule · art · white · whiteroom are kept for the record and refuse to run again.
    public static class ExitShutterSceneBuilder
    {
        private const string MapScene = "Assets/Scenes/Maps/IndoorPool_v1_2.unity";
        private const string RoundScene = "Assets/Scenes/Network/NetworkPool_v1_2.unity";
        private const string ShutterPrefab = "Assets/Maps/PoolV12/Generated/Prefabs/Exterior_Shutter_3.prefab";
        private const string PlayerPrefab = "Assets/Prefabs/Network/NetworkPlayer.prefab";
        private const string SurfaceMaterial = "Assets/Materials/Network/ExitOpenSurface.mat";
        private const string LeafName = "RaisedShutter_NoBlockingLeaf";
        private static readonly Color32 ExitGreen = new(0x40, 0xA6, 0x69, 0xFF);   // 기획서 16.2 출구 오브젝트

        private sealed class Exit
        {
            public ExitId Id; public string Door, Point, Floor;
            public Transform DoorRoot;
            public float Left, Right, FloorY, Top, WallZ, Thickness, Sign;
            public float Width => Right - Left;
            public float Height => Top - FloorY;
            public float CentreX => (Left + Right) * .5f;
            public float OuterZ => WallZ + Sign * Thickness * .5f;
            public Vector3 Outward => new(0f, 0f, Sign);
        }

        private static readonly Exit[] Exits =
        {
            new() { Id = ExitId.StaffDoor, Door = "Buildings/Floor_1F/ExitDoor_1", Point = "GamePoints/Floor_1F/Exit_1",
                Floor = "Buildings/Floor_1F/LD_하역장 · 직원 출입구/Floor_LD_92_108" },
            new() { Id = ExitId.MainGate, Door = "Buildings/Floor_1F/ExitDoor_2", Point = "GamePoints/Floor_1F/Exit_2",
                Floor = "Buildings/Floor_1F/LOB_로비 · 안내데스크/Floor_LOB_0_0" },
        };

        public static void Build()
        {
            string stage = Arg("-exitStage") ?? "shutter";
            try
            {
                float depth = EscapeDepth();
                var map = EditorSceneManager.OpenScene(MapScene, OpenSceneMode.Single);
                foreach (var exit in Exits) Measure(exit);
                foreach (var exit in Exits)
                {
                    if (stage == "survey") Survey(exit);
                    else if (stage == "albedo") { if (exit == Exits[0]) WhiteRoomAlbedo(); }
                    else if (stage == "white" || stage == "whiteroom" || stage == "art" || stage == "shutter" || stage == "blocker" || stage == "vestibule")
                        throw new Exception($"-exitStage {stage} is history (already applied)");
                    else throw new Exception("-exitStage must be survey or albedo");
                }
                if (stage == "survey") { Debug.Log("[ExitShutterSceneBuilder] stage survey PASS (read only, nothing saved)"); EditorApplication.Exit(0); return; }
                if (stage == "albedo") { AssetDatabase.SaveAssets(); Debug.Log("[ExitShutterSceneBuilder] stage albedo PASS (material only, scenes untouched)"); EditorApplication.Exit(0); return; }
                EditorSceneManager.MarkSceneDirty(map);
                if (!EditorSceneManager.SaveScene(map)) throw new Exception("map scene not saved");

                if (stage == "shutter")
                {
                    var round = EditorSceneManager.OpenScene(RoundScene, OpenSceneMode.Single);
                    foreach (var view in Object.FindObjectsByType<ExitView>(FindObjectsInactive.Include))
                    {
                        var filter = view.GetComponent<MeshFilter>();
                        var renderer = view.GetComponent<MeshRenderer>();
                        if (renderer != null) Object.DestroyImmediate(renderer);
                        if (filter != null) Object.DestroyImmediate(filter);
                        EditorUtility.SetDirty(view);
                        Debug.Log($"[ExitShutterSceneBuilder] {view.name}: placeholder cube removed");
                    }
                    EditorSceneManager.MarkSceneDirty(round);
                    if (!EditorSceneManager.SaveScene(round)) throw new Exception("round scene not saved");
                }
                AssetDatabase.SaveAssets();
                Debug.Log($"[ExitShutterSceneBuilder] stage {stage} PASS");
                EditorApplication.Exit(0);
            }
            catch (Exception exception)
            {
                Debug.LogError($"[ExitShutterSceneBuilder] FAIL {exception}");
                EditorApplication.Exit(1);
            }
        }

        // interactRange from the round scene's NetworkRound (2.0 m) — read, never written.
        private static float EscapeDepth()
        {
            var round = EditorSceneManager.OpenScene(RoundScene, OpenSceneMode.Single);
            var component = Object.FindAnyObjectByType<Marco.Network.Round.NetworkRound>(FindObjectsInactive.Include);
            if (component == null) throw new Exception("NetworkRound missing");
            float depth = component.InteractRange;
            Debug.Log($"[ExitShutterSceneBuilder] escape depth (interactRange) {depth}");
            return depth;
        }

        private static void Measure(Exit exit)
        {
            var door = GameObject.Find(exit.Door) ?? throw new Exception("missing " + exit.Door);
            exit.DoorRoot = door.transform;
            if (Quaternion.Angle(door.transform.rotation, Quaternion.identity) > .01f)
                throw new Exception($"{exit.Door} is rotated {door.transform.eulerAngles}");
            Debug.Log($"[ExitShutterSceneBuilder] {exit.Door} transform pos {door.transform.position:F3} scale {door.transform.lossyScale:F3}");
            var jambs = door.transform.Cast<Transform>().Where(t => t.name == "Jamb").Select(t => t.GetComponent<Renderer>().bounds).OrderBy(b => b.center.x).ToArray();
            var header = door.transform.Find("Header").GetComponent<Renderer>().bounds;
            if (jambs.Length != 2) throw new Exception(exit.Door + ": expected 2 jambs");
            var floor = GameObject.Find(exit.Floor) ?? throw new Exception("missing " + exit.Floor);
            var point = GameObject.Find(exit.Point) ?? throw new Exception("missing " + exit.Point);
            exit.Left = jambs[0].max.x; exit.Right = jambs[1].min.x;
            exit.FloorY = floor.transform.Find("Collision").GetComponent<Collider>().bounds.max.y;
            exit.Top = header.min.y;
            exit.WallZ = jambs[0].center.z; exit.Thickness = jambs[0].size.z;
            exit.Sign = Mathf.Sign(exit.WallZ - point.transform.position.z);
            Debug.Log($"[ExitShutterSceneBuilder] {exit.Id} opening x {exit.Left:F3}..{exit.Right:F3} (width {exit.Width:F3}) y {exit.FloorY:F3}..{exit.Top:F3} " +
                      $"(height {exit.Height:F3}) wall z {exit.WallZ:F3} thickness {exit.Thickness:F3} outward {exit.Sign:+0;-0}");
        }

        private static void BuildShutter(Exit exit, float depth)
        {
            var door = exit.DoorRoot;
            if (door.GetComponent<ExitShutter>() != null) throw new Exception(exit.Door + " already has ExitShutter");

            // Temporary pieces out.
            var marker = GameObject.Find(exit.Point).transform.Find("ExitMarker");
            if (marker != null) { Object.DestroyImmediate(marker.gameObject); Log(exit, "ExitMarker removed"); }
            foreach (var old in door.Cast<Transform>().Where(t => t.name == LeafName || t.name == "DoubleDoorLeaf_Open_NoCollision").ToList())
            {
                Log(exit, $"{old.name} removed");
                Object.DestroyImmediate(old.gameObject);
            }

            // The shutter, fitted to the opening. Prefab opening: between its jambs' inner faces, floor to the jamb top.
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(ShutterPrefab) ?? throw new Exception("missing " + ShutterPrefab);
            var prefabJambs = prefab.transform.Cast<Transform>().Where(t => t.name == "Jamb").ToArray();
            float prefabWidth = Mathf.Abs(prefabJambs[0].localPosition.x - prefabJambs[1].localPosition.x) - prefabJambs[0].localScale.x;
            float prefabHeight = prefabJambs[0].localScale.y;
            var shutter = (GameObject)PrefabUtility.InstantiatePrefab(prefab, door.gameObject.scene);
            shutter.name = "ExitShutter";
            shutter.transform.SetParent(door, false);
            shutter.transform.position = new Vector3(exit.CentreX, exit.FloorY, exit.WallZ);
            shutter.transform.localRotation = Quaternion.identity;
            WorldScale(shutter.transform, new Vector3(exit.Width / prefabWidth, exit.Height / prefabHeight, 1f));
            foreach (Transform part in shutter.transform)
                if (part.name != LeafName) part.gameObject.SetActive(false);   // the map's own frame stays
            var leaf = shutter.transform.Find(LeafName);
            Vector3 openPosition = leaf.localPosition, openScale = leaf.localScale;
            var closedPosition = new Vector3(openPosition.x, prefabHeight * .5f, openPosition.z);
            var closedScale = new Vector3(openScale.x, prefabHeight, openScale.z);
            leaf.localPosition = closedPosition; leaf.localScale = closedScale;

            var surfaceRenderer = BuildOutside(exit, depth);

            var component = door.gameObject.AddComponent<ExitShutter>();
            var serialized = new SerializedObject(component);
            serialized.FindProperty("id").enumValueIndex = (int)exit.Id;
            serialized.FindProperty("leaf").objectReferenceValue = leaf;
            serialized.FindProperty("openSurface").objectReferenceValue = surfaceRenderer;
            serialized.FindProperty("leafClosedPosition").vector3Value = closedPosition;
            serialized.FindProperty("leafClosedScale").vector3Value = closedScale;
            serialized.FindProperty("leafOpenPosition").vector3Value = openPosition;
            serialized.FindProperty("leafOpenScale").vector3Value = openScale;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            Log(exit, $"shutter scale {shutter.transform.localScale:F3}");
        }

        private static void BuildArt(Exit exit)
        {
            var door = exit.DoorRoot;
            var component = door.GetComponent<ExitShutter>() ?? throw new Exception(exit.Door + ": ExitShutter missing");
            string artName = exit.Id == ExitId.StaffDoor ? "셔터2 (1)" : "셔터2";   // 셔터2 (1) · 셔터2
            Transform art = null;
            foreach (var root in door.gameObject.scene.GetRootGameObjects())
                foreach (var t in root.GetComponentsInChildren<Transform>(true))
                    if (t.name == artName) { if (art != null) throw new Exception("two objects named " + artName); art = t; }
            if (art == null) throw new Exception("missing " + artName);
            foreach (var old in door.Cast<Transform>().Where(t => t.name == "ExitShutter" || t.name == "ShutterBlocker").ToList())
            {
                Log(exit, $"{old.name} removed (V93 leaf / blocker)");
                Object.DestroyImmediate(old.gameObject);
            }
            var renderer = art.GetComponentInChildren<Renderer>(true) ?? throw new Exception(artName + " has no renderer");
            var collider = art.GetComponentInChildren<Collider>(true) ?? throw new Exception(artName + " has no collider");
            if (!collider.enabled) throw new Exception(artName + " collider is off");
            int axis = 0; float best = -1f;
            for (int i = 0; i < 3; i++)
            {
                var local = Vector3.zero; local[i] = 1f;
                float up = Mathf.Abs(art.TransformDirection(local).y);
                if (up > best) { best = up; axis = i; }
            }
            if (best < .999f) throw new Exception($"{artName}: no local axis is world up ({best:F4})");
            var b = renderer.bounds;
            float ratio = Mathf.Clamp01((b.max.y - exit.Top) / b.size.y);
            var serialized = new SerializedObject(component);
            serialized.FindProperty("art").objectReferenceValue = art;
            serialized.FindProperty("artCollider").objectReferenceValue = collider;
            serialized.FindProperty("artClosedPosition").vector3Value = art.position;
            serialized.FindProperty("artClosedScale").vector3Value = art.localScale;
            serialized.FindProperty("heightAxis").intValue = axis;
            serialized.FindProperty("artTop").floatValue = b.max.y;
            serialized.FindProperty("openRatio").floatValue = ratio;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            // Fit against the measured opening (the escape box is the opening's): report, never change.
            float wallInner = exit.WallZ - exit.Sign * exit.Thickness * .5f, wallOuter = exit.OuterZ;
            Log(exit, $"art {artName} bounds x {b.min.x:F3}..{b.max.x:F3} y {b.min.y:F3}..{b.max.y:F3} z {b.min.z:F3}..{b.max.z:F3}; " +
                      $"opening x {exit.Left:F3}..{exit.Right:F3} y {exit.FloorY:F3}..{exit.Top:F3}, wall z {Mathf.Min(wallInner, wallOuter):F3}..{Mathf.Max(wallInner, wallOuter):F3}; " +
                      $"covers width {(b.min.x <= exit.Left && b.max.x >= exit.Right)}, covers height {(b.min.y <= exit.FloorY + .01f && b.max.y >= exit.Top)}, " +
                      $"overhang x {exit.Left - b.min.x:F3}/{b.max.x - exit.Right:F3}, inside-the-room depth {Mathf.Max(0f, exit.Sign * (wallInner - (exit.Sign > 0 ? b.min.z : b.max.z))):F3}, " +
                      $"past the outer face {Mathf.Max(0f, exit.Sign * ((exit.Sign > 0 ? b.max.z : b.min.z) - wallOuter)):F3}; height axis {axis}, open ratio {ratio:F3} (rolled-up bottom at {b.max.y - ratio * b.size.y:F3}); collider {collider.GetType().Name}");
        }

        private static readonly Color32 ExitGlow = new(0xE8, 0xE8, 0xE8, 0xFF);   // 기획서 16.2 환경 파문 색 (출구 오브젝트)
        private const string WhiteRoomMaterial = "Assets/Materials/Network/ExitRoomWhite.mat";

        private const string BlockoutShaderPath = "Assets/Maps/PoolV12/Shaders/BlockoutSurface.shader";

        private static void WhiteRoomAlbedo()
        {
            if (PlayerSettings.colorSpace != ColorSpace.Gamma) throw new Exception("colour space is not Gamma — the derivation assumes the shader product is the screen value");
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPrefab) ?? throw new Exception("missing " + PlayerPrefab);
            var mic = prefab.GetComponentsInChildren<MonoBehaviour>(true).FirstOrDefault(m => m != null && m.GetType().FullName == "Marco.Network.Vision.MicrophoneVisionController")
                      ?? throw new Exception("no MicrophoneVisionController on " + PlayerPrefab);
            var so = new SerializedObject(mic);
            float intensityMax = so.FindProperty("intensityMax").floatValue;
            Color lightColor = so.FindProperty("worldLightColor").colorValue;
            string shaderText = System.IO.File.ReadAllText(BlockoutShaderPath);
            var match = System.Text.RegularExpressions.Regex.Match(shaderText, @"shade\s*=\s*([0-9.]+)\s*\+\s*([0-9.]+)\s*\*\s*saturate");
            if (!match.Success) throw new Exception("face shade not found in " + BlockoutShaderPath);
            float shadeMax = float.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) + float.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
            Color target = ExitGlow;   // #E8E8E8
            var base_ = new Color(target.r / (intensityMax * lightColor.r * shadeMax), target.g / (intensityMax * lightColor.g * shadeMax),
                                  target.b / (intensityMax * lightColor.b * shadeMax), 1f);
            var material = AssetDatabase.LoadAssetAtPath<Material>(WhiteRoomMaterial) ?? throw new Exception("missing " + WhiteRoomMaterial);
            material.SetColor("_BaseColor", base_);
            EditorUtility.SetDirty(material);
            var lit = new Color(base_.r * intensityMax * lightColor.r * shadeMax, base_.g * intensityMax * lightColor.g * shadeMax, base_.b * intensityMax * lightColor.b * shadeMax);
            Debug.Log($"[ExitShutterSceneBuilder] albedo: intensityMax {intensityMax} · worldLightColor {lightColor} ({PlayerPrefab}) · shadeMax {shadeMax} ({BlockoutShaderPath} \"shade={match.Groups[1].Value}+{match.Groups[2].Value}*…\") " +
                      $"→ base {base_.r:F5} ({base_.r * 255f:F2}/255) · brightest lit {lit.r:F5} = {lit.r * 255f:F2}/255 (#E8E8E8 = 232); darkest face at the brightest light {base_.r * intensityMax * lightColor.r * float.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) * 255f:F1}/255");
        }

        private static void BuildWhiteRoom(Exit exit)
        {
            var vestibule = exit.DoorRoot.parent.Find(VestibuleName(exit)) ?? throw new Exception("missing " + VestibuleName(exit));
            var material = AssetDatabase.LoadAssetAtPath<Material>(WhiteRoomMaterial);
            if (material == null)
            {
                var shader = Shader.Find("PoolV12/BlockoutSurface") ?? throw new Exception("shader PoolV12/BlockoutSurface missing");
                material = new Material(shader) { name = "ExitRoomWhite" };
                material.SetColor("_BaseColor", ExitGlow);
                AssetDatabase.CreateAsset(material, WhiteRoomMaterial);
            }
            int count = 0;
            foreach (var r in vestibule.GetComponentsInChildren<Renderer>(true))
            {
                var mats = new Material[r.sharedMaterials.Length];
                for (int i = 0; i < mats.Length; i++) mats[i] = material;
                r.sharedMaterials = mats; count++;
                Log(exit, $"white room: {r.transform.parent.name}/{r.name} bounds {r.bounds.min:F3}..{r.bounds.max:F3}");
            }
            if (count != 5) throw new Exception($"{VestibuleName(exit)}: expected 5 surfaces, found {count}");
            EditorUtility.SetDirty(exit.DoorRoot.GetComponent<ExitShutter>());
            // The threshold: the room floor's top and the outside floor's top, and the gap between them along the walk.
            var roomFloor = GameObject.Find(exit.Floor).transform.Find("Collision").GetComponent<Collider>().bounds;
            var outFloor = vestibule.Cast<Transform>().First(t => t.name.EndsWith("_Floor")).Find("Collision").GetComponent<Collider>().bounds;
            float overlap = exit.Sign > 0 ? roomFloor.max.z - outFloor.min.z : outFloor.max.z - roomFloor.min.z;
            Log(exit, $"threshold: room floor top {roomFloor.max.y:F3}, outside floor top {outFloor.max.y:F3} (step {outFloor.max.y - roomFloor.max.y:F3}), floors overlap {overlap:F3} along the walk");
        }

        private static void Survey(Exit exit)
        {
            var door = exit.DoorRoot;
            var point = GameObject.Find(exit.Point).transform;
            int rings = point.Cast<Transform>().Count(t => t.name == "ExitRing_Visual");
            var ringMats = point.Cast<Transform>().Where(t => t.name == "ExitRing_Visual").Select(t => t.GetComponent<Renderer>()?.sharedMaterial?.name).Distinct();
            Log(exit, $"survey: {exit.Point}/ExitRing_Visual × {rings} (materials {string.Join(",", ringMats)}), centre {point.position:F2}");
            var surface = door.Find("ExitOpenSurface");
            Log(exit, $"survey: exit surface quad {(surface != null ? $"{door.name}/ExitOpenSurface at {surface.position:F2}, material {surface.GetComponent<Renderer>()?.sharedMaterial?.name}" : "none")}");
            var vestibule = door.parent.Find(VestibuleName(exit));
            if (vestibule != null)
                foreach (var t in vestibule.GetComponentsInChildren<Transform>(true))
                {
                    var r = t.GetComponent<Renderer>(); var c = t.GetComponent<Collider>();
                    if (r == null && c == null) continue;
                    Log(exit, $"survey: {VestibuleName(exit)}/{t.parent.name}/{t.name} {(r != null ? $"visual {r.bounds.min:F2}..{r.bounds.max:F2} {r.sharedMaterial?.name}" : "")}{(c != null ? $" collider {c.bounds.min:F2}..{c.bounds.max:F2}" : "")}");
                }
            float zIn = exit.WallZ - exit.Sign * exit.Thickness * .5f;
            foreach (float z in new[] { zIn + exit.Sign * .02f, exit.WallZ, exit.OuterZ - exit.Sign * .02f, exit.OuterZ + exit.Sign * .5f })
            {
                var from = new Vector3(exit.CentreX, 1f, z);
                bool hit = Physics.Raycast(from, Vector3.down, out var down, 3f, ~0, QueryTriggerInteraction.Ignore);
                Log(exit, $"survey: floor under ({exit.CentreX:F2}, z {z:F3}): {(hit ? $"{down.collider.name} ({down.collider.transform.parent?.name}) top {down.point.y:F3}" : "NOTHING — a gap")}");
            }
            var mid = new Vector3(exit.CentreX, 1f, exit.OuterZ + exit.Sign * 1.2f);
            bool up = Physics.Raycast(mid, Vector3.up, out var above, 20f, ~0, QueryTriggerInteraction.Ignore);
            Log(exit, $"survey: above the outside centre: {(up ? $"{above.collider.name} at y {above.point.y:F2}" : "NOTHING — open to the sky")}");
            var art = door.GetComponent<ExitShutter>();
            Log(exit, $"survey: ExitShutter on {door.name}: {(art != null)}");
        }

        private static void BuildWhite(Exit exit, float depth)
        {
            var door = exit.DoorRoot;
            var component = door.GetComponent<ExitShutter>() ?? throw new Exception(exit.Door + ": ExitShutter missing");
            var point = GameObject.Find(exit.Point).transform;
            var rings = point.Cast<Transform>().Where(t => t.name == "ExitRing_Visual").ToList();
            foreach (var r in rings) Object.DestroyImmediate(r.gameObject);
            Log(exit, $"ExitRing_Visual × {rings.Count} removed");
            var surface = door.Find("ExitOpenSurface");
            if (surface != null) { Object.DestroyImmediate(surface.gameObject); Log(exit, "ExitOpenSurface (green quad) removed"); }
            var old = door.parent.Find(VestibuleName(exit));
            if (old != null) { Object.DestroyImmediate(old.gameObject); Log(exit, $"{VestibuleName(exit)} removed (rebuilt below)"); }

            float outside = depth + PlayerRadius();
            var floorPart = GameObject.Find(exit.Floor);
            var wallPart = NearestWall(new Vector3(exit.CentreX, 2f, exit.WallZ), door);
            float floorThickness = floorPart.transform.Find("Collision").GetComponent<Collider>().bounds.size.y;
            float wallThickness = wallPart.transform.Find("Collision").GetComponent<Collider>().bounds.size.z;
            var root = new GameObject(VestibuleName(exit)).transform;
            root.SetParent(door.parent, false);
            float s = exit.Sign, zIn = exit.WallZ - s * exit.Thickness * .5f, zOut = exit.OuterZ, h = exit.Height, w = exit.Width;
            float zEnd = zOut + s * outside;                                   // the far wall's inner face
            float spanX = w + 2f * wallThickness;
            // Floor: from the wall's inner face (fills the slot under the doorway) to under the far wall.
            float floorLen = Mathf.Abs((zEnd + s * wallThickness) - zIn);
            Copy(floorPart, root, "Floor", new Vector3(exit.CentreX, exit.FloorY - floorThickness * .5f, (zIn + zEnd + s * wallThickness) * .5f),
                new Vector3(spanX, floorThickness, floorLen), true);
            for (int side = -1; side <= 1; side += 2)
                Copy(wallPart, root, side < 0 ? "WallLeft" : "WallRight",
                    new Vector3(exit.CentreX + side * (w + wallThickness) * .5f, exit.FloorY + h * .5f, (zOut + zEnd) * .5f),
                    new Vector3(wallThickness, h, outside), true);
            Copy(wallPart, root, "WallFar", new Vector3(exit.CentreX, exit.FloorY + h * .5f, zEnd + s * wallThickness * .5f),
                new Vector3(spanX, h, wallThickness), true);
            var ceiling = Copy(floorPart, root, "Ceiling", new Vector3(exit.CentreX, exit.FloorY + h + floorThickness * .5f, (zOut + zEnd + s * wallThickness) * .5f),
                new Vector3(spanX, floorThickness, outside + wallThickness), true);
            var meta = ceiling.GetComponent("PoolV12Part");
            meta.GetType().GetField("category").SetValue(meta, "Ceiling");

            var glow = root.GetComponentsInChildren<Renderer>(true).ToArray();
            var serialized = new SerializedObject(component);
            var list = serialized.FindProperty("glowRenderers");
            list.arraySize = glow.Length;
            for (int i = 0; i < glow.Length; i++) list.GetArrayElementAtIndex(i).objectReferenceValue = glow[i];
            serialized.FindProperty("glowMaterial").objectReferenceValue = SurfaceMaterialAsset();
            serialized.ApplyModifiedPropertiesWithoutUndo();
            Log(exit, $"outside rebuilt as a closed tube: inside {w:F3} × {h:F3} × {outside:F2} (floor from the wall's inner face z {zIn:F3}), " +
                      $"walls copy of {wallPart.name}, floor · ceiling copy of {floorPart.name}; glow renderers {glow.Length}");
        }

        // The exit surface material becomes the exit glow: #E8E8E8 (16.2 환경 파문 색), flat, not lit, no light source.
        private static void WhiteMaterial()
        {
            var material = SurfaceMaterialAsset();
            material.SetColor("_BaseColor", ExitGlow);
            EditorUtility.SetDirty(material);
            Debug.Log($"[ExitShutterSceneBuilder] {SurfaceMaterial}: _BaseColor #E8E8E8");
        }

        // Outside floor and walls (전실): copies of the next room's floor part and the nearest wall part, `depth` + the player capsule's
        // radius deep — a player pressed against the far wall still has the centre inside the escape box (≤ depth). Its far wall is
        // collision only: the exit surface is its inner face. Returns the surface renderer (off: no glow while closed).
        private static Renderer BuildOutside(Exit exit, float depth)
        {
            var door = exit.DoorRoot;
            float radius = PlayerRadius();
            float outside = depth + radius;
            var floorPart = GameObject.Find(exit.Floor);
            var wallPart = NearestWall(new Vector3(exit.CentreX, 2f, exit.WallZ), door);
            float floorThickness = floorPart.transform.Find("Collision").GetComponent<Collider>().bounds.size.y;
            float wallThickness = wallPart.transform.Find("Collision").GetComponent<Collider>().bounds.size.z;
            float wallHeight = wallPart.transform.Find("Collision").GetComponent<Collider>().bounds.size.y;
            var root = new GameObject(VestibuleName(exit)).transform;
            root.SetParent(door.parent, false);
            float zOut = exit.OuterZ, s = exit.Sign;
            Copy(floorPart, root, "Floor",
                new Vector3(exit.CentreX, exit.FloorY - floorThickness * .5f, zOut + s * (outside + wallThickness) * .5f),
                new Vector3(exit.Width + 2f * wallThickness, floorThickness, outside + wallThickness), true);
            for (int side = -1; side <= 1; side += 2)
                Copy(wallPart, root, side < 0 ? "WallLeft" : "WallRight",
                    new Vector3(exit.CentreX + side * (exit.Width + wallThickness) * .5f, exit.FloorY + wallHeight * .5f, zOut + s * outside * .5f),
                    new Vector3(wallThickness, wallHeight, outside), true);
            Copy(wallPart, root, "WallFar",
                new Vector3(exit.CentreX, exit.FloorY + wallHeight * .5f, zOut + s * (outside + wallThickness * .5f)),
                new Vector3(exit.Width + 2f * wallThickness, wallHeight, wallThickness), false);

            var surface = GameObject.CreatePrimitive(PrimitiveType.Quad);
            Object.DestroyImmediate(surface.GetComponent<Collider>());
            surface.name = "ExitOpenSurface";
            surface.transform.SetParent(door, false);
            surface.transform.position = new Vector3(exit.CentreX, exit.FloorY + exit.Height * .5f, zOut + s * outside);
            surface.transform.rotation = Quaternion.LookRotation(exit.Outward);   // a quad faces -forward: back into the building
            WorldScale(surface.transform, new Vector3(exit.Width, exit.Height, 1f));
            var surfaceRenderer = surface.GetComponent<MeshRenderer>();
            surfaceRenderer.sharedMaterial = SurfaceMaterialAsset();
            surfaceRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            surfaceRenderer.receiveShadows = false;
            surfaceRenderer.enabled = false;
            Log(exit, $"outside depth {outside:F2} (= {depth} + {radius}), floor copy of {floorPart.name}, walls copy of {wallPart.name} " +
                      $"(thickness {wallThickness:F2}, height {wallHeight:F2})");
            return surfaceRenderer;
        }

        private static string VestibuleName(Exit exit) => $"ExitVestibule_{(exit.Id == ExitId.StaffDoor ? 1 : 2)}";

        // [11-29 V93 후속] rebuilds the outside (전실) and its exit surface at the corrected depth (escape depth + radius; was + skin too,
        // which left a player against the far wall at about 2.05 m — outside the 2.0 m box).
        private static void RebuildOutside(Exit exit, float depth)
        {
            var door = exit.DoorRoot;
            var component = door.GetComponent<ExitShutter>() ?? throw new Exception(exit.Door + ": run -exitStage shutter first");
            var old = door.parent.Find(VestibuleName(exit)) ?? throw new Exception("missing " + VestibuleName(exit));
            Object.DestroyImmediate(old.gameObject);
            var oldSurface = door.Find("ExitOpenSurface") ?? throw new Exception("missing ExitOpenSurface");
            Object.DestroyImmediate(oldSurface.gameObject);
            var surfaceRenderer = BuildOutside(exit, depth);
            var serialized = new SerializedObject(component);
            serialized.FindProperty("openSurface").objectReferenceValue = surfaceRenderer;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void BuildBlocker(Exit exit, float depth)
        {
            var door = exit.DoorRoot;
            var component = door.GetComponent<ExitShutter>() ?? throw new Exception(exit.Door + ": run -exitStage shutter first");
            if (door.Find("ShutterBlocker") != null) throw new Exception(exit.Door + " already has ShutterBlocker");
            // Under the door: the door's own map part (ExternalDoor, no sound occlusion, no tag blocking) is the blocker's.
            var blocker = new GameObject("ShutterBlocker");
            blocker.transform.SetParent(door, false);
            blocker.transform.position = new Vector3(exit.CentreX, exit.FloorY + exit.Height * .5f, exit.WallZ);
            blocker.transform.rotation = Quaternion.identity;
            WorldScale(blocker.transform, Vector3.one);
            var box = blocker.AddComponent<BoxCollider>();
            box.size = new Vector3(exit.Width, exit.Height, exit.Thickness);
            var serialized = new SerializedObject(component);
            serialized.FindProperty("blocker").objectReferenceValue = box;
            serialized.FindProperty("boxOrigin").vector3Value = new Vector3(exit.CentreX, exit.FloorY, exit.OuterZ);
            serialized.FindProperty("outward").vector3Value = exit.Outward;
            serialized.FindProperty("width").floatValue = exit.Width;
            serialized.FindProperty("height").floatValue = exit.Height;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            Log(exit, $"blocker {box.size:F3} at {blocker.transform.position:F3}; escape box origin {new Vector3(exit.CentreX, exit.FloorY, exit.OuterZ):F3} " +
                      $"outward {exit.Outward} {exit.Width:F3} × {exit.Height:F3} × {depth}");
        }

        // A copy of a map part (its PoolV12Part metadata, materials and colliders) resized to one box. Each child keeps its role:
        // the visual and the collision both become the box (built-in cube mesh, unit box collider).
        private static GameObject Copy(GameObject part, Transform parent, string name, Vector3 centre, Vector3 size, bool visual)
        {
            var copy = Object.Instantiate(part, parent);
            copy.name = $"{parent.name}_{name}";
            copy.transform.position = Vector3.zero; copy.transform.rotation = Quaternion.identity; copy.transform.localScale = Vector3.one;
            foreach (var child in copy.transform.Cast<Transform>().ToList())
            {
                if (child.GetComponent<Renderer>() != null && !visual) { Object.DestroyImmediate(child.gameObject); continue; }
                child.position = centre; child.rotation = Quaternion.identity; WorldScale(child, size);
                if (child.TryGetComponent<BoxCollider>(out var collider)) { collider.center = Vector3.zero; collider.size = Vector3.one; }
            }
            var meta = copy.GetComponent("PoolV12Part");
            var type = meta.GetType();
            type.GetField("designId").SetValue(meta, copy.name);
            type.GetField("displayName").SetValue(meta, "출구 전실");
            type.GetField("designPosition").SetValue(meta, new Vector3(centre.x, centre.y - size.y * .5f, centre.z));
            type.GetField("designSize").SetValue(meta, size);
            type.GetField("note").SetValue(meta, "[11-29 V93 · V97] ExitShutterSceneBuilder — 출구 밖 전실(탈출 판정 상자 자리)");
            return copy;
        }

        // Sets the scale so the transform's world (lossy) scale is `size` (parents are never rotated here).
        private static void WorldScale(Transform t, Vector3 size)
        {
            var parent = t.parent != null ? t.parent.lossyScale : Vector3.one;
            t.localScale = new Vector3(size.x / parent.x, size.y / parent.y, size.z / parent.z);
        }

        private static GameObject NearestWall(Vector3 at, Transform door)
        {
            GameObject best = null; float bestDistance = float.MaxValue;
            foreach (var component in Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Exclude))
            {
                if (component == null || component.GetType().Name != "PoolV12Part") continue;
                if (component.GetType().GetField("category").GetValue(component) as string != "Wall") continue;
                var collision = component.transform.Find("Collision");
                if (collision == null || !collision.TryGetComponent<Collider>(out var collider)) continue;
                if (Mathf.Abs(collider.bounds.center.z - at.z) > .05f) continue;   // in the exit's own wall line
                float distance = (collider.bounds.ClosestPoint(at) - at).sqrMagnitude;
                if (distance < bestDistance) { bestDistance = distance; best = component.gameObject; }
            }
            return best ?? throw new Exception("no wall next to " + door.name);
        }

        private static float PlayerRadius()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PlayerPrefab) ?? throw new Exception("missing " + PlayerPrefab);
            return prefab.GetComponent<CharacterController>().radius;
        }

        private static Material SurfaceMaterialAsset()
        {
            var material = AssetDatabase.LoadAssetAtPath<Material>(SurfaceMaterial);
            if (material != null) return material;
            var shader = Shader.Find("Marco/Network/ExitOpenSurface") ?? throw new Exception("shader Marco/Network/ExitOpenSurface missing");
            material = new Material(shader) { name = "ExitOpenSurface" };
            material.SetColor("_BaseColor", ExitGreen);
            AssetDatabase.CreateAsset(material, SurfaceMaterial);
            return material;
        }

        private static void Log(Exit exit, string message) => Debug.Log($"[ExitShutterSceneBuilder] {exit.Id}: {message}");

        private static string Arg(string name)
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i + 1 < args.Length; i++) if (args[i] == name) return args[i + 1];
            return null;
        }
    }
}
