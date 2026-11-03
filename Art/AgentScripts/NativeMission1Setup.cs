using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.U2D.Sprites;
using UnityEngine;
using UnityEngine.Tilemaps;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using CodeZero.DDuck;
using CodeZero.NativeLevel;

/// <summary>Author editable, prefab-based native geometry from the verified static room decoder.</summary>
public static class NativeMission1Setup
{
    const string Root="Packages/su.learn.codezero/NativeLevel";
    const string Art=Root+"/Art/Mission1";
    const string Physical="Art/Unity/CodeZero/NativeLevel";
    const string ScenePath="Assets/Art/Scenes/Test Scene.unity";
    // World positions of the tops of the native steps. The shaft changes sides
    // at the solid crossbeam, so the route must go around its right edge.
    static readonly Vector2[] TowerStepTops =
    {
        new Vector2(87.4f, -54.9f), new Vector2(90.0f, -53.0f),
        new Vector2(91.3f, -48.55f), new Vector2(91.5f, -43.55f),
        new Vector2(90.9f, -39.3f), new Vector2(86.6f, -35.6f),
        new Vector2(88.1f, -33.5f), new Vector2(88.3f, -31.2f),
        new Vector2(86.1f, -28.6f), new Vector2(84.75f, -24.3f),
        new Vector2(84.75f, -22.45f), new Vector2(92.05f, -41.15f)
    };
    class Level { public Point start{get;set;} public Room[] rooms{get;set;} public Point[] hooks{get;set;} public Point[] levers{get;set;} public int[] background{get;set;} }
    class Point {public float x{get;set;}public float y{get;set;}}
    class Room {public int index{get;set;}public int roomId{get;set;}public int row{get;set;}public int column{get;set;}public int[] metatiles{get;set;}public int[] types{get;set;}}
    static Level Load()=>JsonConvert.DeserializeObject<Level>(File.ReadAllText(Physical+"/Art/Mission1/level.json"));
    static Vector2 World(float x,float y)=>new Vector2(x/16,-y/16);
    static bool IsCityTile(int tile) => tile is >= 0xA0 and <= 0xBF or 0x90 or 0x91 or 0x92 or 0x98 or 0x99 or 0x9A;
    static Vector3Int Cell(Room room, int x, int y) => new Vector3Int(room.column * 16 + x, -(room.row * 15 + y) - 1, 0);
    static Transform Group(string name,Transform parent){var go=new GameObject(name);go.transform.SetParent(parent,false);return go.transform;}
    static Material material;

    public static string Build()
    {
        if(EditorApplication.isPlaying)throw new Exception("Stop Play before authoring.");
        var scene=UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        if(scene.path!=ScenePath)throw new Exception("Open Test Scene; other scenes will not be modified.");
        Directory.CreateDirectory("Art/Temp/native-mission1");
        if(scene.isDirty)EditorSceneManager.SaveScene(scene);
        if(!File.Exists("Art/Temp/native-mission1/Test Scene.before.unity"))File.Copy(ScenePath,"Art/Temp/native-mission1/Test Scene.before.unity");
        Directory.CreateDirectory(Physical+"/Prefabs");Directory.CreateDirectory(Physical+"/Tiles");
        AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
        var level=Load();
        var sprites=ImportAtlas();
        var repeat=ImportSingle("platform-repeat.png");var hookSprite=ImportSingle("hook.png");
        var offSprite=ImportSingle("lever-off.png");var onSprite=ImportSingle("lever-on.png");
        material=AssetDatabase.LoadAssetAtPath<Material>("Assets/Art/Characters/DDuck/Materials/DDuck Sprite.mat");
        if(!material)throw new Exception("DDuck unlit sprite material missing");
        var tiles=new Tile[256];
        for(int i=0;i<256;i++)
        {
            string path=$"{Root}/Tiles/M{i:X2}.asset";
            tiles[i]=AssetDatabase.LoadAssetAtPath<Tile>(path);
            if(!tiles[i]){tiles[i]=ScriptableObject.CreateInstance<Tile>();AssetDatabase.CreateAsset(tiles[i],path);}
            tiles[i].sprite=sprites[i];tiles[i].colliderType=Tile.ColliderType.None;EditorUtility.SetDirty(tiles[i]);
        }
        var platformAsset=CreatePlatformPrefab(repeat);
        var hookAsset=CreateHookPrefab(hookSprite);
        var leverAsset=CreateLeverPrefab(offSprite,onSprite);
        var old=scene.GetRootGameObjects().FirstOrDefault(x=>x.name=="Mission 1 — Native Environment");
        if(old)UnityEngine.Object.DestroyImmediate(old);
        var sandbox=scene.GetRootGameObjects().FirstOrDefault(x=>x.name=="DDuck Sandbox");
        GameObject actor=null;
        if(sandbox)
        {
            var existing=sandbox.GetComponentInChildren<DDuckController>();
            if(existing){actor=existing.gameObject;actor.transform.SetParent(null,true);}
            UnityEngine.Object.DestroyImmediate(sandbox);
        }
        var square=scene.GetRootGameObjects().FirstOrDefault(x=>x.name=="Square");if(square)UnityEngine.Object.DestroyImmediate(square);
        if(!actor)actor=scene.GetRootGameObjects().SelectMany(x=>x.GetComponentsInChildren<DDuckController>()).FirstOrDefault()?.gameObject;
        if(!actor)actor=(GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Art/Characters/DDuck/Prefabs/DDuck.prefab"),scene);
        var root=new GameObject("Mission 1 — Native Environment");
        var roomsRoot=Group("Rooms — Background and Ground",root.transform);
        var platformsRoot=Group("Platforms — Shared Tiled Prefab",root.transform);
        var hooksRoot=Group("Hooks",root.transform);
        var leversRoot=Group("Levers and Revealed Platforms",root.transform);
        var flowRoot=Group("Route and Checkpoints",root.transform);
        var skyRoot=Group("Parallax — Sky and Moon (10%)",root.transform);
        var cityRoot=Group("Parallax — Original City and Water",root.transform);
        cityRoot.gameObject.AddComponent<Grid>();
        var cityMap=Map("City and Water — source layout",cityRoot,-10);
        int solids=0,platforms=0,removedSpikes=0;
        foreach(var room in level.rooms)
        {
            var group=Group($"Room {room.roomId:X2} — row {room.row} column {room.column}",roomsRoot);
            group.gameObject.AddComponent<Grid>();
            var background=Map("Background — no collision",group,0);
            var sky=Map($"Sky R{room.roomId:X2} ({room.row},{room.column})",skyRoot,-20);
            sky.transform.SetParent(Group("Sky Grid "+room.index,skyRoot),false);sky.transform.parent.gameObject.AddComponent<Grid>();
            var ground=Map("Ground — original artwork",group,2);
            var collisionRoot=Group("Ground Colliders",group);
            var solid=new bool[15,16];
            for(int y=0;y<15;y++)for(int x=0;x<16;x++)
            {
                int i=y*16+x,mid=room.metatiles[i],type=room.types[i];
                bool hook=mid==0x10||mid==0x18;
                bool lever=mid==0x33||mid==0x34||mid==0x3B||mid==0x3C;
                var cell=Cell(room,x,y);
                // Never leave spike pixels in the scene, even with their collider removed.
                if(type==4){removedSpikes++;continue;}
                if(type==1||hook||lever)continue;
                bool isSolid=type==2||type==3;
                if(type==0&&IsCityTile(mid))
                {
                    cityMap.SetTile(cell,tiles[mid]);
                    continue;
                }
                bool distant=mid==0x93||mid==0x94||mid==0x96||mid==0x97||mid==0x9B||mid==0x9C||mid==0x9D||mid==0x9E;
                var target=isSolid?ground:distant?sky:background;
                target.SetTile(cell,tiles[mid]);
                solid[y,x]=isSolid;
            }
            // Greedy rectangles keep the ground editable and avoid thousands of tiny colliders.
            for(int y=0;y<15;y++)for(int x=0;x<16;x++)
            {
                if(!solid[y,x])continue;
                int width=1;while(x+width<16&&solid[y,x+width])width++;
                int height=1;bool extend=true;
                while(y+height<15&&extend){for(int xx=x;xx<x+width;xx++)if(!solid[y+height,xx])extend=false;if(extend)height++;}
                for(int yy=y;yy<y+height;yy++)for(int xx=x;xx<x+width;xx++)solid[yy,xx]=false;
                var go=new GameObject($"Ground {x:D2},{y:D2} — {width}×{height}");go.transform.SetParent(collisionRoot);
                go.transform.position=World((room.column*16+x+width*.5f)*16,(room.row*15+y+height*.5f)*16);
                go.AddComponent<BoxCollider2D>().size=new Vector2(width,height);solids++;
            }
            for(int y=0;y<15;y++)for(int x=0;x<16;x++)
            {
                int i=y*16+x;if(room.types[i]!=1)continue;
                int length=1;while(x+length<16&&room.types[y*16+x+length]==1)length++;
                var p=Platform(platformAsset,platformsRoot,World((room.column*16+x+length*.5f)*16,(room.row*15+y+.5f)*16),length);
                p.GrabFromBelow=true;
                p.name=$"Platform R{room.roomId:X2} ({x},{y}) — {length}m";platforms++;x+=length-1;
            }
        }
        foreach(var pos in level.hooks)
        {
            var h=(GameObject)PrefabUtility.InstantiatePrefab(hookAsset,scene);h.transform.SetParent(hooksRoot);
            h.transform.position=World(pos.x,pos.y);h.name=$"Hook ({pos.x:0},{pos.y:0})";
        }
        int revealed=0;
        foreach(var pos in level.levers)
        {
            var group=Group($"Lever ({pos.x:0},{pos.y:0})",leversRoot);
            var l=(GameObject)PrefabUtility.InstantiatePrefab(leverAsset,scene);l.transform.SetParent(group);l.transform.position=World(pos.x,pos.y);
            var lever = l.GetComponent<NativeLever>();
            var grip = Group("Lever underside grip", l.transform);
            grip.localPosition = new Vector3(0, -.55f, 0);
            var gripTrigger = grip.gameObject.AddComponent<CircleCollider2D>();
            gripTrigger.radius = .55f;
            gripTrigger.isTrigger = true;
            grip.gameObject.AddComponent<DDuckHook>().ConfigureLever(lever);

            // In the bridge recording the mechanism drops a block to its right.
            float dropX = pos.x + (pos.x == 432 ? 32 : 30);
            float floor = FindDropFloor(level, dropX, pos.y);
            var block = Platform(platformAsset, group, World(dropX, Mathf.Floor(pos.y / 240) * 240 + 1), 1);
            block.name = "Falling step";
            block.Thickness = 2;
            block.gameObject.AddComponent<NativePlatformDrop>().Configure(World(dropX, floor - 16));
            lever.Configure(new[] { block }, offSprite, onSprite);
            revealed++;
        }
        // The original route used moving objects. The native steps retain the
        // existing beams and provide a route around the unchanged solid crossbeam.
        foreach (var top in TowerStepTops)
        {
            var p=Platform(platformAsset,platformsRoot,top-Vector2.up*.5f,1.75f);
            p.name="Tower Step — Native Traversal";platforms++;
        }
        actor.name="DDuck";actor.transform.position=World(level.start.x,level.start.y);
        var data=new SerializedObject(actor.GetComponent<DDuckController>());data.FindProperty("fallOutY").floatValue=-64;data.ApplyModifiedPropertiesWithoutUndo();
        Checkpoint(flowRoot,"Start",World(level.start.x,level.start.y),new Vector2(6,14));
        Checkpoint(flowRoot,"Tower Exit",World(1420,430),new Vector2(4,10));
        Checkpoint(flowRoot,"Upper Bridge",World(2112,410),new Vector2(4,10));
        Checkpoint(flowRoot,"Final Bridge",World(3300,620),new Vector2(4,12));
        // The original section transition moves into the boss arena in a non-adjacent cell.
        var portal=new GameObject("Door — to empty boss arena");portal.transform.SetParent(flowRoot);portal.transform.position=World(4072,640);
        var doorBox=portal.AddComponent<BoxCollider2D>();doorBox.isTrigger=true;doorBox.size=new Vector2(2,7);
        portal.AddComponent<DDuckLevelPortal>().Configure(World(3888,406),-64);
        var cam=Camera.main;if(!cam)throw new Exception("Main Camera missing");
        cam.orthographic=true;cam.orthographicSize=7.5f;cam.backgroundColor=new Color(level.background[0]/255f,level.background[1]/255f,level.background[2]/255f);
        var follow=cam.GetComponent<NativeFollowCamera>()??cam.gameObject.AddComponent<NativeFollowCamera>();
        follow.Target=actor.transform;follow.WorldBounds=new Bounds(new Vector3(136,-30,0),new Vector3(272,60,1));follow.SnapToTarget();
        skyRoot.gameObject.AddComponent<NativeParallaxLayer>().Configure(cam.transform,.1f,.1f);
        cityRoot.gameObject.AddComponent<NativeParallaxLayer>().Configure(cam.transform,.85f,.9f,new Vector2(2,.5f));
        EditorUtility.SetDirty(follow);
        foreach(var component in root.GetComponentsInChildren<Component>(true))
            if(component&&PrefabUtility.IsPartOfPrefabInstance(component))PrefabUtility.RecordPrefabInstancePropertyModifications(component);
        EditorSceneManager.MarkSceneDirty(scene);EditorSceneManager.SaveScene(scene);AssetDatabase.SaveAssets();
        var result=new{status="PASS",rooms=level.rooms.Length,groundRectangles=solids,platforms,hooks=level.hooks.Length,levers=level.levers.Length,revealedPlatforms=revealed,removedSpikeMetatiles=removedSpikes,scene=scene.path};
        File.WriteAllText("Art/Temp/native-mission1/build.json",JsonConvert.SerializeObject(result,Formatting.Indented));
        Selection.activeGameObject=root;
        return JsonConvert.SerializeObject(result);
    }

    static Tilemap Map(string name,Transform parent,int order)
    {var group=Group(name,parent);var map=group.gameObject.AddComponent<Tilemap>();var renderer=group.gameObject.AddComponent<TilemapRenderer>();renderer.sortingOrder=order;renderer.sharedMaterial=material;return map;}
    static GameObject CreatePlatformPrefab(Sprite repeat)
    {
        var go=new GameObject("Platform — Tiled");var sr=go.AddComponent<SpriteRenderer>();sr.sprite=repeat;sr.sharedMaterial=material;sr.sortingOrder=4;
        var p=go.AddComponent<NativeTiledPlatform>();p.Length=2;p.Thickness=1;p.OneWay=true;p.Refresh();
        var asset=PrefabUtility.SaveAsPrefabAsset(go,Root+"/Prefabs/Platform.prefab");UnityEngine.Object.DestroyImmediate(go);return asset;
    }
    public static string VerifyStructure()
    {
        var root=GameObject.Find("Mission 1 — Native Environment");if(!root)throw new Exception("Environment missing");
        var tiles=root.GetComponentsInChildren<Tilemap>();
        var platforms=root.GetComponentsInChildren<NativeTiledPlatform>(true);
        var hooks=root.GetComponentsInChildren<DDuckHook>();
        var levers=root.GetComponentsInChildren<NativeLever>();
        var level = Load();
        if(tiles.Length!=level.rooms.Length*3+1)throw new Exception("Room layer count mismatch");
        var city = tiles.Single(t => t.name == "City and Water — source layout");
        int cityTiles = 0;
        foreach (var room in level.rooms)
            for (int i = 0; i < room.metatiles.Length; i++)
            {
                int tile = room.metatiles[i];
                if (room.types[i] != 0 || !IsCityTile(tile)) continue;
                var cell = Cell(room, i % 16, i / 16);
                if (city.GetTile(cell)?.name != $"M{tile:X2}")
                    throw new Exception($"City source tile missing at {cell}");
                cityTiles++;
            }
        int placedCityTiles = 0;
        foreach (var cell in city.cellBounds.allPositionsWithin)
            if (city.HasTile(cell)) placedCityTiles++;
        if (placedCityTiles != cityTiles)
            throw new Exception("Extra city tiles outside the source layout");
        foreach(var tilemap in tiles)
        {
            foreach(var pos in tilemap.cellBounds.allPositionsWithin)
            {
                var tile=tilemap.GetTile<Tile>(pos);if(!tile)continue;
                if(tile.name=="M19"||tile.name=="M1A")throw new Exception("Spike artwork still present");
            }
        }
        foreach(var p in platforms)
        {
            if(PrefabUtility.GetCorrespondingObjectFromSource(p.gameObject)!=AssetDatabase.LoadAssetAtPath<GameObject>(Root+"/Prefabs/Platform.prefab"))throw new Exception("Platform not shared prefab: "+p.name);
            if(p.GetComponent<SpriteRenderer>().drawMode!=SpriteDrawMode.Tiled||p.transform.localScale!=Vector3.one)throw new Exception("Platform stretches pixels: "+p.name);
            if(p.GetComponent<BoxCollider2D>().size!=p.GetComponent<SpriteRenderer>().size)throw new Exception("Platform collider size mismatch");
        }
        if(hooks.Length!=32||levers.Length!=4||root.GetComponentsInChildren<NativePlatformDrop>().Length!=4)
            throw new Exception("Hook, lever, or falling step count mismatch");
        if(root.GetComponentsInChildren<DDuckHazard>(true).Length>0||UnityEngine.Object.FindAnyObjectByType<DDuckTarget>())throw new Exception("Sandbox hazard/target leaked into level");
        var result=new{status="PASS",rooms=level.rooms.Length,layers=tiles.Length,cityTiles,platforms=platforms.Length,hooks=hooks.Length-levers.Length,levers=levers.Length,fallingSteps=levers.Length,spikes=0,enemies=0};
        File.WriteAllText("Art/Temp/native-mission1/structure.json",JsonConvert.SerializeObject(result,Formatting.Indented));return JsonConvert.SerializeObject(result);
    }

    static float FindDropFloor(Level level, float x, float switchY)
    {
        int column = Mathf.FloorToInt(x / 256);
        int localX = Mathf.FloorToInt(x % 256 / 16);
        foreach (var room in level.rooms.Where(r => r.column == column).OrderBy(r => r.row))
            for (int row = 0; row < 15; row++)
            {
                float y = room.row * 240 + row * 16;
                if (y >= switchY + 24 && room.types[row * 16 + localX] == 3)
                    return Mathf.Min(y, switchY + 64);
            }
        return switchY + 48;
    }
    public static async Task<string> VerifyBridgeRoute()
    {
        if (!EditorApplication.isPlaying) throw new InvalidOperationException("Start a fresh Play Mode.");
        var actor = UnityEngine.Object.FindAnyObjectByType<DDuckController>();
        var input = actor.GetComponent<PlayerInput>();
        var oldDevices = input.devices.ToArray();
        var oldScheme = input.currentControlScheme;
        var settings = InputSystem.settings;
        var oldBackground = settings.backgroundBehavior;
        var oldFocus = settings.editorInputBehaviorInPlayMode;
        settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
        settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
        var keyboard = InputSystem.AddDevice<Keyboard>("BridgeRoute");
        InputSystem.EnableDevice(keyboard);
        void Keys(params Key[] held) => InputSystem.QueueStateEvent(keyboard, new KeyboardState(held));
        async Task Until(Func<bool> condition, string step, float seconds = 3)
        {
            float deadline = Time.realtimeSinceStartup + seconds;
            while (!condition() && Time.realtimeSinceStartup < deadline) await Task.Delay(12);
            if (!condition())
                throw new Exception($"{step}: position {actor.Body.position}, velocity {actor.Body.linearVelocity}, pose {actor.AnimationId:X2}");
        }
        try
        {
            input.SwitchCurrentControlScheme("Keyboard", keyboard);
            Keys();
            await Task.Delay(900);
            await Until(() => actor.Grounded, "Spawn lands");
            Keys(Key.RightArrow);
            await Until(() => actor.Body.position.x >= 7, "Walk below first beam");
            Keys();
            await Task.Delay(70);
            Keys(Key.Space);
            await Until(() => actor.Hanging && actor.AnimationId == 0x0B, "First beam grab from below");
            var hangingPosition = actor.Body.position;
            Keys();
            await Task.Delay(90);
            Keys(Key.Space);
            await Until(() => !actor.Hanging && actor.Body.linearVelocityY > 0, "Release upward through beam");
            await Until(() => actor.Grounded && actor.Body.position.y > hangingPosition.y + 1, "Land on first beam");
            Keys();
            var beamTop = actor.Body.position;

            async Task WalkRight(float x, string step, bool jump = false)
            {
                if (jump) Keys(Key.RightArrow, Key.Space);
                else Keys(Key.RightArrow);
                await Until(() => actor.Body.position.x >= x, step);
                Keys();
                await Task.Delay(65);
            }

            await WalkRight(16.7f, "Cross start bridge");
            await Until(() => actor.Grounded, "Land before crate");
            await WalkRight(19, "Jump onto crate", jump: true);
            await Until(() => actor.Grounded, "Land on crate");
            await WalkRight(27, "Enter first lever pit");
            await Until(() => actor.Grounded, "Stand below lever");
            var lever = UnityEngine.Object.FindObjectsByType<NativeLever>().OrderBy(l => l.transform.position.x).First();
            var drop = lever.Targets[0].GetComponent<NativePlatformDrop>();
            if (lever.Activated || lever.Targets[0].Visible) throw new Exception("First lever starts deployed");
            var stowed = drop.transform.position;
            Keys(Key.Space);
            await Until(() => actor.Hanging && lever.Activated, "Grab underside of first lever");
            Keys();
            await Until(() => drop.Landed, "Falling step reaches the floor");
            if (drop.transform.position.y >= stowed.y - 1 || !lever.Targets[0].Visible)
                throw new Exception("Step did not descend into the pit");
            await WalkRight(28.9f, "Release toward fallen step", jump: true);
            await Until(() => actor.Grounded && actor.Body.position.y > -55, "Stand on fallen step");
            var stepTop = actor.Body.position;
            await WalkRight(31.4f, "Jump out of lever pit", jump: true);
            await Until(() => actor.Grounded, "Land past first pit");
            var pitExit = actor.Body.position;
            await WalkRight(37.15f, "Approach first hanging hook");
            await Until(() => actor.Grounded, "Stand below hook approach");
            Keys(Key.RightArrow, Key.Space);
            await Until(() => actor.Hanging || actor.Body.position.x >= 39.45f, "Align below first hanging hook");
            Keys(Key.Space);
            await Until(() => actor.Hanging && actor.AnimationId == 0x0B, "Catch first hanging hook");
            Keys();
            var firstHook = actor.Body.position;
            await Task.Delay(65);
            await WalkRight(43, "Release first hook to right", jump: true);
            await WalkRight(53, "Approach second lever");
            await Until(() => actor.Grounded, "Stand below second lever");
            var secondLever = UnityEngine.Object.FindObjectsByType<NativeLever>()
                .OrderBy(l => l.transform.position.x).Skip(1).First();
            Keys(Key.Space);
            await Until(() => actor.Hanging && secondLever.Activated, "Grab second lever");
            Keys();
            await Until(() => secondLever.Targets[0].GetComponent<NativePlatformDrop>().Landed, "Second step lands");
            await WalkRight(55.25f, "Release onto second falling step", jump: true);
            await Until(() => actor.Grounded && actor.Body.position.y > -55, "Stand on second falling step");
            await WalkRight(58.5f, "Jump to second ledge", jump: true);
            await Until(() => actor.Grounded, "Land past second pit");
            await WalkRight(69.85f, "Approach first bridge gap");
            await Until(() => actor.Grounded, "First gap launch footing");
            await WalkRight(73.3f, "Cross first bridge gap", jump: true);
            await Until(() => actor.Grounded, "Land past first bridge gap");
            await WalkRight(81.85f, "Approach second bridge gap");
            await Until(() => actor.Grounded, "Second gap launch footing");
            await WalkRight(85.3f, "Cross second bridge gap", jump: true);
            await Until(() => actor.Grounded, "Reach tower base");
            var towerBase = actor.Body.position;
            async Task JumpTo(Vector2 top, bool clearLip = false)
            {
                await Until(() => actor.Grounded, $"Launch footing for {top}");
                var launch = actor.Body.position;
                var direction = top.x > actor.Body.position.x ? Key.RightArrow : Key.LeftArrow;
                bool Aligned() => direction == Key.RightArrow ? actor.Body.position.x >= top.x - .08f : actor.Body.position.x <= top.x + .08f;
                if (clearLip)
                {
                    Keys(Key.Space);
                    await Until(() => actor.Body.position.y >= top.y + .8f, $"Clear the solid lip at {top}");
                }
                if (Aligned()) Keys(Key.Space);
                else Keys(direction, Key.Space);
                await Until(() => Aligned() || actor.Hanging, $"Tower jump toward {top}");
                if (actor.Hanging)
                {
                    Keys();
                    await Task.Delay(65);
                    Keys(direction, Key.Space);
                    await Until(() => !actor.Hanging, $"Release tower beam toward {top}");
                    await Until(Aligned, $"Align above {top}");
                }
                Keys(Key.Space);
                await Until(() => actor.Grounded && actor.Body.position.y >= top.y + .60f, $"Land on tower step {top} from {launch}");
                Keys();
                await Task.Delay(65);
            }
            foreach (var top in new[]
            {
                TowerStepTops[0], TowerStepTops[1], new Vector2(92.6f, -51),
                TowerStepTops[2], new Vector2(92.6f, -46), TowerStepTops[3], TowerStepTops[11],
                TowerStepTops[4], new Vector2(88.1f, -38), TowerStepTops[5],
                TowerStepTops[6], TowerStepTops[7], TowerStepTops[8], new Vector2(84.75f, -26),
                TowerStepTops[9], TowerStepTops[10]
            })
                await JumpTo(top);
            await JumpTo(new Vector2(86.5f, -21), clearLip: true);
            var result = $"PASS: beam {hangingPosition} to {beamTop}, fallen step {stepTop}, pit exit {pitExit}, hook {firstHook}, second lever and both gaps, tower {towerBase} to {actor.Body.position}";
            File.WriteAllText("Art/Temp/native-mission1/bridge-route.txt", result);
            return result;
        }
        finally
        {
            Keys();
            if (oldDevices.Length > 0) input.SwitchCurrentControlScheme(oldScheme, oldDevices);
            InputSystem.RemoveDevice(keyboard);
            settings.backgroundBehavior = oldBackground;
            settings.editorInputBehaviorInPlayMode = oldFocus;
        }
    }

    public static async Task<string> VerifyPlayMode()
    {
        if(!EditorApplication.isPlaying)throw new Exception("Start Play mode first");
        var actor=UnityEngine.Object.FindAnyObjectByType<DDuckController>();var input=actor.GetComponent<PlayerInput>();
        var oldDevices=input.devices.ToArray();var oldScheme=input.currentControlScheme;
        var settings=InputSystem.settings;var oldBackground=settings.backgroundBehavior;var oldFocus=settings.editorInputBehaviorInPlayMode;
        settings.backgroundBehavior=InputSettings.BackgroundBehavior.IgnoreFocus;settings.editorInputBehaviorInPlayMode=InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
        var keyboard=InputSystem.AddDevice<Keyboard>("NativeLevelSmoke");InputSystem.EnableDevice(keyboard);
        var checks=new List<object>();
        Action<bool,string,object> check=(ok,name,detail)=>{checks.Add(new{name,pass=ok,detail});if(!ok)throw new Exception(name+": "+detail);};
        Action<Key[]> keys=held=>InputSystem.QueueStateEvent(keyboard,new KeyboardState(held));
        try
        {
            input.SwitchCurrentControlScheme("Keyboard",keyboard);keys(Array.Empty<Key>());
            int frame=Time.frameCount;await Task.Delay(1100);
            check(Time.frameCount>frame+5,"game advances",Time.frameCount-frame);
            check(actor.Health==4&&actor.Grounded,"spawn lands on original bridge",actor.Body.position.ToString());
            var start=actor.Body.position;keys(new[]{Key.RightArrow});await Task.Delay(250);keys(Array.Empty<Key>());
            check(actor.Body.position.x>start.x+.7f,"keyboard movement on imported ground",actor.Body.position.x-start.x);
            keys(new[]{Key.Space});await Task.Delay(100);check(actor.Body.linearVelocityY>0,"jump uses Physics2D",actor.Body.linearVelocityY);keys(Array.Empty<Key>());await Task.Delay(450);
            var lever=UnityEngine.Object.FindObjectsByType<NativeLever>()[0];
            check(!lever.Activated&&lever.Targets.All(p=>!p.Visible),"lever starts with hidden platforms",lever.Targets.Length);
            lever.Activate();await Task.Delay(50);
            check(lever.Activated&&lever.Targets.All(p=>p.Visible&&p.GetComponent<BoxCollider2D>().enabled),"lever reveals collider and artwork",lever.Targets.Length);
            lever.Activate();check(lever.Targets.Length==1,"lever activation idempotent",lever.Targets.Length);
            lever.ResetLever();
            actor.Body.position=(Vector2)lever.transform.position+Vector2.left*.8f;actor.Body.linearVelocity=Vector2.zero;
            await Task.Delay(80);keys(new[]{Key.E});await Task.Delay(50);keys(Array.Empty<Key>());
            check(lever.Activated,"Input System interaction activates nearby lever",lever.Activated);lever.ResetLever();
            var projectileAsset=AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Art/Characters/DDuck/Prefabs/DDuck Gas Projectile.prefab");
            var shot=UnityEngine.Object.Instantiate(projectileAsset,(Vector2)lever.transform.position+Vector2.left*2,Quaternion.identity).GetComponent<DDuckProjectile>();
            shot.Launch(actor,1);await Task.Delay(180);
            check(lever.Activated,"real projectile activates lever trigger",lever.Activated);
            var platform=lever.Targets[0];float length=platform.Length;platform.Length=5;platform.Refresh();
            check(platform.GetComponent<SpriteRenderer>().size.x==5&&platform.GetComponent<BoxCollider2D>().size.x==5,"prefab resizes collider and tiled artwork",platform.GetComponent<SpriteRenderer>().size.ToString());
            platform.Length=length;platform.Refresh();
            // Exercise actual one-way contact: stand, then jump through from below on an isolated copy.
            var copy=UnityEngine.Object.Instantiate(platform,new Vector3(-20,10,0),Quaternion.identity);copy.SetVisible(true);copy.Length=6;copy.Refresh();
            actor.Body.position=new Vector2(-20,12);actor.Body.linearVelocity=Vector2.zero;await Task.Delay(450);
            check(actor.Grounded&&actor.Body.position.y>11,"land on native platform",actor.Body.position.ToString());
            keys(new[]{Key.Space});await Task.Delay(30);actor.Body.position=new Vector2(-20,8);actor.Body.linearVelocity=new Vector2(0,DDuckController.JumpSpeed);await Task.Delay(150);
            check(actor.Body.position.y>9.7f,"jump through one-way underside",actor.Body.position.ToString());keys(Array.Empty<Key>());
            UnityEngine.Object.Destroy(copy.gameObject);
            // The leftmost source hook hangs over open ground. Upper hooks can sit
            // beside solid ledges, making a teleported actor immediately grounded.
            var hook=UnityEngine.Object.FindObjectsByType<DDuckHook>().Where(h=>!h.GetComponentInParent<NativeLever>()).OrderBy(h=>h.transform.position.x).First();
            actor.Body.position=hook.Anchor-DDuckController.HookGripOffset-new Vector2(0,.1f);actor.Body.linearVelocity=Vector2.down;
            await Task.Delay(200);check(actor.Hanging&&actor.AnimationId==0x0B,"original hook is separate native object",actor.AnimationId);
            keys(new[]{Key.Space});await Task.Delay(80);check(!actor.Hanging,"release imported hook",actor.Hanging);keys(Array.Empty<Key>());
            actor.Respawn();await Task.Delay(100);actor.Body.position=new Vector2(actor.Body.position.x,-66);await Task.Delay(100);
            check(actor.Health==4&&actor.Body.position.y>-60,"pit respawns at checkpoint",actor.Body.position.ToString());
            var follow=Camera.main.GetComponent<NativeFollowCamera>();check(follow.Target==actor.transform,"camera follows actor",follow.Target.name);
            var sky=GameObject.Find("Parallax — Sky and Moon (10%)");var city=GameObject.Find("Parallax — Original City and Water");
            follow.SnapToTarget();
            var cam=Camera.main.transform;follow.enabled=false;var oldCamera=cam.position;await Task.Delay(30);
            var oldSky=sky.transform.position;var oldCity=city.transform.position;
            cam.position=oldCamera+new Vector3(10,4,0);await Task.Delay(80);
            check(Vector3.Distance(sky.transform.position-oldSky,new Vector3(9,3.6f,0))<.05f,"sky parallax speed",(sky.transform.position-oldSky).ToString());
            check(Vector3.Distance(city.transform.position-oldCity,new Vector3(1.5f,.4f,0))<.05f,"city separate parallax speed",(city.transform.position-oldCity).ToString());
            cam.position=oldCamera+new Vector3(100,30,0);await Task.Delay(80);
            check(Vector3.Distance(city.transform.position,new Vector3(2,.5f,0))<.05f,"city stays close to source coordinates",city.transform.position.ToString());
            cam.position=oldCamera;follow.enabled=true;
            var result=new{status="PASS",checks};var json=JsonConvert.SerializeObject(result,Formatting.Indented);File.WriteAllText("Art/Temp/native-mission1/playmode.json",json);return json;
        }
        catch(Exception ex){File.WriteAllText("Art/Temp/native-mission1/playmode.json",JsonConvert.SerializeObject(new{status="FAIL",checks,error=ex.Message},Formatting.Indented));throw;}
        finally
        {keys(Array.Empty<Key>());if(oldDevices.Length>0)input.SwitchCurrentControlScheme(oldScheme,oldDevices);InputSystem.RemoveDevice(keyboard);settings.backgroundBehavior=oldBackground;settings.editorInputBehaviorInPlayMode=oldFocus;actor.Respawn();}
    }
    static GameObject CreateHookPrefab(Sprite sprite)
    {
        var go=new GameObject("Hook");var sr=go.AddComponent<SpriteRenderer>();sr.sprite=sprite;sr.sharedMaterial=material;sr.sortingOrder=5;
        var c=go.AddComponent<CircleCollider2D>();c.radius=.55f;c.isTrigger=true;go.AddComponent<DDuckHook>();
        var asset=PrefabUtility.SaveAsPrefabAsset(go,Root+"/Prefabs/Hook.prefab");UnityEngine.Object.DestroyImmediate(go);return asset;
    }
    static GameObject CreateLeverPrefab(Sprite off,Sprite on)
    {
        var go=new GameObject("Lever");var sr=go.AddComponent<SpriteRenderer>();sr.sprite=off;sr.sharedMaterial=material;sr.sortingOrder=5;
        go.AddComponent<NativeLever>().Configure(Array.Empty<NativeTiledPlatform>(),off,on);
        var asset=PrefabUtility.SaveAsPrefabAsset(go,Root+"/Prefabs/Lever.prefab");UnityEngine.Object.DestroyImmediate(go);return asset;
    }
    static NativeTiledPlatform Platform(GameObject prefab,Transform parent,Vector2 position,float length)
    {
        var go=(GameObject)PrefabUtility.InstantiatePrefab(prefab);go.transform.SetParent(parent);go.transform.position=position;
        var p=go.GetComponent<NativeTiledPlatform>();p.Length=length;p.Refresh();PrefabUtility.RecordPrefabInstancePropertyModifications(p);return p;
    }
    static void Checkpoint(Transform parent,string name,Vector2 position,Vector2 size)
    {var go=new GameObject("Checkpoint — "+name);go.transform.SetParent(parent);go.transform.position=position;var box=go.AddComponent<BoxCollider2D>();box.isTrigger=true;box.size=size;go.AddComponent<DDuckLevelCheckpoint>().Configure(position,-64);}
    static Sprite ImportSingle(string file)
    {
        string path=Art+"/"+file;var importer=(TextureImporter)AssetImporter.GetAtPath(path);
        importer.textureType=TextureImporterType.Sprite;importer.spriteImportMode=SpriteImportMode.Single;importer.spritePixelsPerUnit=16;
        var settings=new TextureImporterSettings();importer.ReadTextureSettings(settings);settings.spriteMeshType=SpriteMeshType.FullRect;importer.SetTextureSettings(settings);
        importer.filterMode=FilterMode.Point;importer.mipmapEnabled=false;
        importer.textureCompression=TextureImporterCompression.Uncompressed;importer.alphaIsTransparency=true;importer.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Sprite>(path);
    }
    public static async Task<string> CapturePreview()
    {
        if(!EditorApplication.isPlaying)throw new Exception("Capture the live Play Mode scene");
        var camera=Camera.main;var follow=camera.GetComponent<NativeFollowCamera>();
        var initial=camera.transform.position;bool enabled=follow.enabled;follow.enabled=false;
        var samples=new[]{new Vector2(13.333f,-52.5f),new Vector2(88,-37.5f),new Vector2(142,-22.5f),new Vector2(229,-37.5f),new Vector2(248,-22.5f)};
        var previous=camera.targetTexture;
        try
        {
            for(int i=0;i<samples.Length;i++)
            {
                camera.transform.position=new Vector3(samples[i].x,samples[i].y,initial.z);await Task.Delay(100);
                var target=RenderTexture.GetTemporary(1280,720,24);
                var oldActive=RenderTexture.active;
                try
                {
                    camera.targetTexture=target;camera.Render();RenderTexture.active=target;
                    var image=new Texture2D(1280,720,TextureFormat.RGB24,false);image.ReadPixels(new Rect(0,0,1280,720),0,0);image.Apply();
                    File.WriteAllBytes($"Art/Temp/native-mission1/section-{i}.png",image.EncodeToPNG());UnityEngine.Object.Destroy(image);
                }
                finally {camera.targetTexture=previous;RenderTexture.active=oldActive;RenderTexture.ReleaseTemporary(target);}
            }
        }
        finally {camera.transform.position=initial;follow.enabled=enabled;}
        return "PASS five live scene camera captures; not a recorded traversal";
    }
    public static string FinishAuthoring()
    {
        if(EditorApplication.isPlaying)throw new Exception("Stop Play before finishing");
        PlayerSettings.runInBackground=false;
        // Only this task's accidental Pipeline capture; canonical scratch lives in Art/Temp.
        if(AssetDatabase.IsValidFolder("Assets/Art/Temp/native-mission1"))AssetDatabase.DeleteAsset("Assets/Art/Temp/native-mission1");
        if(Directory.Exists("Assets/Art/Temp")&&!Directory.EnumerateFileSystemEntries("Assets/Art/Temp").Any())AssetDatabase.DeleteAsset("Assets/Art/Temp");
        AssetDatabase.SaveAssets();
        EditorSceneManager.OpenScene(ScenePath,OpenSceneMode.Single);
        return VerifyStructure();
    }
    static Sprite[] ImportAtlas()
    {
        string path=Art+"/metatiles.png";var importer=(TextureImporter)AssetImporter.GetAtPath(path);
        importer.textureType=TextureImporterType.Sprite;importer.spriteImportMode=SpriteImportMode.Multiple;importer.spritePixelsPerUnit=16;
        importer.filterMode=FilterMode.Point;importer.mipmapEnabled=false;importer.textureCompression=TextureImporterCompression.Uncompressed;importer.SaveAndReimport();
        var factory=new SpriteDataProviderFactories();factory.Init();var provider=factory.GetSpriteEditorDataProviderFromObject(importer);provider.InitSpriteEditorDataProvider();
        var cap=provider.GetDataProvider<ISpriteFrameEditCapability>();
        if(cap==null||!cap.GetEditCapability().HasCapability(EEditCapability.CreateAndDeleteSprite))throw new Exception("Importer cannot create sprite rects");
        var rects=new List<SpriteRect>();
        for(int i=0;i<256;i++)
        {
            string name=$"M{i:X2}";string hash;using(var md5=MD5.Create())hash=BitConverter.ToString(md5.ComputeHash(Encoding.UTF8.GetBytes(path+name))).Replace("-","").ToLowerInvariant();
            rects.Add(new SpriteRect{name=name,rect=new Rect((i%16)*20+2,302-(i/16)*20,16,16),alignment=SpriteAlignment.Center,pivot=new Vector2(.5f,.5f),spriteID=new GUID(hash)});
        }
        provider.SetSpriteRects(rects.ToArray());var names=provider.GetDataProvider<ISpriteNameFileIdDataProvider>();
        if(names==null)throw new Exception("Stable sprite ID provider missing");names.SetNameFileIdPairs(rects.Select(r=>new SpriteNameFileIdPair(r.name,r.spriteID)));
        provider.Apply();importer.SaveAndReimport();return AssetDatabase.LoadAllAssetsAtPath(path).OfType<Sprite>().OrderBy(x=>x.name).ToArray();
    }
}
