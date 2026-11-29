using System;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
namespace EchoProtocol.Salvage.Editor
{
    public static class SalvageBaseAuthoring
    {
        private const string Folder="Assets/Salvage/Resources/Salvage/MapModules/";
        private static void ConfigureBase(SalvageMapModule module)
        {
            var wall=module.GetComponentsInChildren<Transform>(true).First(t=>t.name=="Start_Wall_West_02");
            wall.gameObject.SetActive(false);PrefabUtility.RecordPrefabInstancePropertyModifications(wall.gameObject);
            if(!module.GetComponentsInChildren<SalvageBaseDoor>(true).Any(d=>d.name=="Salvage West Wall Switch"))
            {
                var original=module.GetComponentsInChildren<SalvageBaseDoor>(true).First();
                var gate=UnityEngine.Object.Instantiate(original.gameObject,module.transform);
                gate.name="Salvage West Wall Switch";gate.transform.localPosition=new Vector3(-15,0,0);gate.transform.localRotation=Quaternion.Euler(0,270,0);
            }
            module.Sockets=new[]{new SalvageMapSocket{Position=new Vector3(0,0,-15),Direction=2,Width=4.6f},new SalvageMapSocket{Position=new Vector3(-15,0,0),Direction=3,Width=4.6f}};
            EditorUtility.SetDirty(module);PrefabUtility.RecordPrefabInstancePropertyModifications(module);
        }
        public static void ValidateNavigation()
        {
            string path=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"salvage-two-exit-navigation.txt");
            var source=UnityEngine.Object.FindAnyObjectByType<SalvageSite>();
            var active=UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            var preview=EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Additive);
            SalvageRandomMap map=null;
            try
            {
                var copy=UnityEngine.Object.Instantiate(source.gameObject);
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(copy,preview);
                var site=copy.GetComponent<SalvageSite>();map=site.RandomMap;
                map.FixedBase.transform.position+=Vector3.right*5000;site.TerminalPoint.position+=Vector3.right*5000;site.ReturnPoint.position+=Vector3.right*5000;
                Transform Anchor(Transform original){var g=new GameObject(original.name+"_Validation");g.transform.SetParent(copy.transform);g.transform.position=original.position+Vector3.right*5000;g.transform.rotation=original.rotation;return g.transform;}
                site.CrewSpawn=Anchor(source.CrewSpawn);site.CrewSpawns=source.CrewSpawns.Select(Anchor).ToArray();
                foreach(var door in site.GetComponentsInChildren<SalvageBaseDoor>(true)){door.ClosedPanels.SetActive(false);door.OpenPassage.SetActive(true);}
                string report="";int revision=1;
                foreach(int seed in new[]{7,14321,987654})
                {
                    System.IO.File.WriteAllText(path,report+"BUILDING "+seed);
                    bool built=false;
                    for(int retry=0;retry<12;retry++)
                    {var plan=map.Plan(unchecked(seed+retry*104729));if(map.Build(plan,revision++)){built=true;break;}}
                    if(!built)
                    {
                        var vertices=UnityEngine.AI.NavMesh.CalculateTriangulation().vertices;
                        var point=site.CrewPosition(0);UnityEngine.AI.NavMesh.SamplePosition(point,out var nearest,10000,UnityEngine.AI.NavMesh.AllAreas);
                        Physics.Raycast(point+Vector3.up*3,Vector3.down,out var floor,10,~0,QueryTriggerInteraction.Ignore);
                        throw new InvalidOperationException(map.LastError+" crew="+point+" base="+map.FixedBase.transform.position+" floor="+floor.point+" nearest="+nearest.position+" vertices="+vertices.Length);
                    }
                    report+="PASS seed="+seed+" lootPoints="+map.LootSpawns.Count+" navigationSamples="+map.NavigationSamples.Count+"\n";
                }
                System.IO.File.WriteAllText(path,report+"ALL_PASSED");
            }
            catch(Exception error){System.IO.File.AppendAllText(path,"\nFAILED "+error);}
            finally
            {
                if(map!=null)typeof(SalvageRandomMap).GetMethod("Clear",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).Invoke(map,null);
                UnityEngine.SceneManagement.SceneManager.SetActiveScene(active);EditorSceneManager.CloseScene(preview,true);
            }
        }
        public static string Apply()
        {
            if(EditorApplication.isPlaying)throw new InvalidOperationException("Edit mode required.");
            var site=UnityEngine.Object.FindAnyObjectByType<SalvageSite>();
            if(site==null||site.gameObject.scene.path!="Assets/Salvage/Scenes/Salvage_SciFi.unity")throw new InvalidOperationException("Open Salvage scene first.");
            var room=PrefabUtility.LoadPrefabContents(Folder+"Salvage_Service.prefab");
            try
            {
                room.name="Salvage_LoopJunction";var module=room.GetComponent<SalvageMapModule>();
                module.Sockets=Enumerable.Range(0,4).Select(d=>new SalvageMapSocket{Position=SalvageMapLayout.Direction(d)*15,Direction=d,Width=4.6f}).ToArray();
                PrefabUtility.SaveAsPrefabAsset(room,Folder+"Salvage_LoopJunction.prefab");
            }
            finally{PrefabUtility.UnloadPrefabContents(room);}
            var asset=PrefabUtility.LoadPrefabContents(Folder+"Salvage_Base.prefab");
            try{ConfigureBase(asset.GetComponent<SalvageMapModule>());PrefabUtility.SaveAsPrefabAsset(asset,Folder+"Salvage_Base.prefab");}
            finally{PrefabUtility.UnloadPrefabContents(asset);}
            ConfigureBase(site.RandomMap.FixedBase);
            var junction=AssetDatabase.LoadAssetAtPath<GameObject>(Folder+"Salvage_LoopJunction.prefab").GetComponent<SalvageMapModule>();
            if(!site.RandomMap.Rooms.Any(m=>m.name==junction.name))site.RandomMap.Rooms=site.RandomMap.Rooms.Concat(new[]{junction}).ToArray();
            var center=site.RandomMap.FixedBase.transform.position;
            site.TerminalPoint.position=new Vector3(center.x,site.TerminalPoint.position.y,center.z);
            site.ReturnPoint.position=new Vector3(center.x,site.ReturnPoint.position.y,center.z);
            EditorUtility.SetDirty(site.RandomMap);EditorUtility.SetDirty(site);
            PrefabUtility.RecordPrefabInstancePropertyModifications(site.RandomMap);
            EditorSceneManager.MarkSceneDirty(site.gameObject.scene);EditorSceneManager.SaveScene(site.gameObject.scene);
            AssetDatabase.SaveAssets();return "Saved central terminal, west exit and decorated loop junction.";
        }
    }
}
