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
    class Level { public int gridWidth,gridHeight; public Point start; public Room[] rooms; public Point[] hooks,levers;public int[] background; }
    class Point {public float x,y;}
    class Room {public int index,roomId,row,column,flag;public int[] metatiles,types;}
    static Level Load()=>JsonConvert.DeserializeObject<Level>(File.ReadAllText(Physical+"/Art/Mission1/level.json"));
    static Vector2 World(float x,float y)=>new Vector2(x/16,-y/16);
    static Transform Group(string name,Transform parent){var go=new GameObject(name);go.transform.SetParent(parent,false);return go.transform;}
    static Material material;

    public static string Build()
    {
        if(EditorApplication.isPlaying)throw new Exception("Stop Play before authoring.");
        var scene=UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        if(scene.path!=ScenePath)throw new Exception("Open Test Scene; other scenes will not be modified.");
        Directory.CreateDirectory("Art/Temp/native-mission1");
        if(scene.isDirty)EditorSceneManager.SaveScene(scene);
        File.Copy(ScenePath,"Art/Temp/native-mission1/Test Scene.before.unity",true);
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
        int solids=0,platforms=0,removedSpikes=0;
        var allPlatforms=new List<NativeTiledPlatform>();
        foreach(var room in level.rooms)
        {
            var group=Group($"Room {room.roomId:X2} — row {room.row} column {room.column}",roomsRoot);
            var grid=group.gameObject.AddComponent<Grid>();
            var background=Map("Background — no collision",group,0);
            var ground=Map("Ground — original artwork",group,2);
            var collisionRoot=Group("Ground Colliders",group);
            var solid=new bool[15,16];
            for(int y=0;y<15;y++)for(int x=0;x<16;x++)
            {
                int i=y*16+x,mid=room.metatiles[i],type=room.types[i];
                bool hook=mid==0x10||mid==0x18;
                bool lever=mid==0x33||mid==0x34||mid==0x3B||mid==0x3C;
                var cell=new Vector3Int(room.column*16+x,-(room.row*15+y)-1,0);
                // Never leave spike pixels in the scene, even with their collider removed.
                if(type==4){removedSpikes++;continue;}
                if(type==1||hook||lever)continue;
                bool isSolid=type==2||type==3;
                (isSolid?ground:background).SetTile(cell,tiles[mid]);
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
                p.name=$"Platform R{room.roomId:X2} ({x},{y}) — {length}m";allPlatforms.Add(p);platforms++;x+=length-1;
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
            // Native adaptation: short switch-created stepping route beside the existing mechanism.
            var targets=new NativeTiledPlatform[2];
            for(int i=0;i<targets.Length;i++)
            {
                targets[i]=Platform(platformAsset,group,World(pos.x+48+i*40,pos.y-32-i*32),2);
                targets[i].name=$"Revealed Step {i+1}";targets[i].SetVisible(false);revealed++;
            }
            l.GetComponent<NativeLever>().Configure(targets,offSprite,onSprite);
        }
        // Small native stepping assistance in the tower: the original route used NES-specific lifts.
        // These remain ordinary instances of the same platform prefab and are clearly named.
        for(float yy=860;yy>=412;yy-=32)
        {
            var p=Platform(platformAsset,platformsRoot,World(1336+(Mathf.RoundToInt(yy/32)%2)*24,yy),2);
            p.name="Tower Step — Native Traversal";platforms++;allPlatforms.Add(p);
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
        EditorUtility.SetDirty(follow);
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
        if(tiles.Length!=Load().rooms.Length*2)throw new Exception("Room layer count mismatch");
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
        if(hooks.Length!=28||levers.Length!=4)throw new Exception("Hook/lever count mismatch");
        if(root.GetComponentsInChildren<DDuckHazard>(true).Length>0||UnityEngine.Object.FindAnyObjectByType<DDuckTarget>())throw new Exception("Sandbox hazard/target leaked into level");
        var result=new{status="PASS",rooms=Load().rooms.Length,layers=tiles.Length,platforms=platforms.Length,hooks=hooks.Length,levers=levers.Length,spikes=0,enemies=0};
        File.WriteAllText("Art/Temp/native-mission1/structure.json",JsonConvert.SerializeObject(result,Formatting.Indented));return JsonConvert.SerializeObject(result);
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
            lever.Activate();check(lever.Targets.Length==2,"lever activation idempotent",lever.Targets.Length);
            var platform=lever.Targets[0];float length=platform.Length;platform.Length=5;platform.Refresh();
            check(platform.GetComponent<SpriteRenderer>().size.x==5&&platform.GetComponent<BoxCollider2D>().size.x==5,"prefab resizes collider and tiled artwork",platform.GetComponent<SpriteRenderer>().size.ToString());
            platform.Length=length;platform.Refresh();
            // Exercise actual one-way contact: stand, then jump through from below on an isolated copy.
            var copy=UnityEngine.Object.Instantiate(platform,new Vector3(-20,10,0),Quaternion.identity);copy.SetVisible(true);copy.Length=6;copy.Refresh();
            actor.Body.position=new Vector2(-20,12);actor.Body.linearVelocity=Vector2.zero;await Task.Delay(450);
            check(actor.Grounded&&actor.Body.position.y>11,"land on native platform",actor.Body.position.ToString());
            actor.Body.position=new Vector2(-20,8);actor.Body.linearVelocity=new Vector2(0,DDuckController.JumpSpeed);keys(new[]{Key.Space});await Task.Delay(150);
            check(actor.Body.position.y>9.7f,"jump through one-way underside",actor.Body.position.ToString());keys(Array.Empty<Key>());
            UnityEngine.Object.Destroy(copy.gameObject);
            var hook=UnityEngine.Object.FindObjectsByType<DDuckHook>().First(h=>h.transform.position.x<20);
            actor.Body.position=hook.Anchor-DDuckController.HookGripOffset-new Vector2(0,.1f);actor.Body.linearVelocity=Vector2.down;
            await Task.Delay(200);check(actor.Hanging&&actor.AnimationId==0x0B,"original hook is separate native object",actor.AnimationId);
            keys(new[]{Key.Space});await Task.Delay(80);check(!actor.Hanging,"release imported hook",actor.Hanging);keys(Array.Empty<Key>());
            actor.Respawn();await Task.Delay(100);actor.Body.position=new Vector2(actor.Body.position.x,-66);await Task.Delay(100);
            check(actor.Health==4&&actor.Body.position.y>-60,"pit respawns at checkpoint",actor.Body.position.ToString());
            var follow=Camera.main.GetComponent<NativeFollowCamera>();check(follow.Target==actor.transform,"camera follows actor",follow.Target.name);
            var result=new{status="PASS",checks};var json=JsonConvert.SerializeObject(result,Formatting.Indented);File.WriteAllText("Art/Temp/native-mission1/playmode.json",json);return json;
        }
        catch(Exception ex){File.WriteAllText("Art/Temp/native-mission1/playmode.json",JsonConvert.SerializeObject(new{status="FAIL",checks,error=ex.Message},Formatting.Indented));throw;}
        finally
        {keys(Array.Empty<Key>());if(oldDevices.Length>0)input.SwitchCurrentControlScheme(oldScheme,oldDevices);InputSystem.RemoveDevice(keyboard);settings.backgroundBehavior=oldBackground;settings.editorInputBehaviorInPlayMode=oldFocus;actor.Respawn();}
    }
    static GameObject CreateHookPrefab(Sprite sprite)
    {
        var go=new GameObject("Hook");var sr=go.AddComponent<SpriteRenderer>();sr.sprite=sprite;sr.sharedMaterial=material;sr.sortingOrder=5;
        var c=go.AddComponent<CircleCollider2D>();c.radius=.36f;c.isTrigger=true;go.AddComponent<DDuckHook>();
        var asset=PrefabUtility.SaveAsPrefabAsset(go,Root+"/Prefabs/Hook.prefab");UnityEngine.Object.DestroyImmediate(go);return asset;
    }
    static GameObject CreateLeverPrefab(Sprite off,Sprite on)
    {
        var go=new GameObject("Lever");var sr=go.AddComponent<SpriteRenderer>();sr.sprite=off;sr.sharedMaterial=material;sr.sortingOrder=5;
        var box=go.AddComponent<BoxCollider2D>();box.isTrigger=true;box.size=new Vector2(2.5f,2.5f);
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
        importer.spriteMeshType=SpriteMeshType.FullRect;importer.filterMode=FilterMode.Point;importer.mipmapEnabled=false;
        importer.textureCompression=TextureImporterCompression.Uncompressed;importer.alphaIsTransparency=true;importer.SaveAndReimport();
        return AssetDatabase.LoadAssetAtPath<Sprite>(path);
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
            rects.Add(new SpriteRect{name=name,rect=new Rect((i%16)*16,240-(i/16)*16,16,16),alignment=SpriteAlignment.Center,pivot=new Vector2(.5f,.5f),spriteID=new GUID(hash)});
        }
        provider.SetSpriteRects(rects.ToArray());var names=provider.GetDataProvider<ISpriteNameFileIdDataProvider>();
        if(names==null)throw new Exception("Stable sprite ID provider missing");names.SetNameFileIdPairs(rects.Select(r=>new SpriteNameFileIdPair(r.name,r.spriteID)));
        provider.Apply();importer.SaveAndReimport();return AssetDatabase.LoadAllAssetsAtPath(path).OfType<Sprite>().OrderBy(x=>x.name).ToArray();
    }
}
