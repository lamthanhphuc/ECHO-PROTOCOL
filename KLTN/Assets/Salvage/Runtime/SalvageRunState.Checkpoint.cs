using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;
using Fusion;
using EchoProtocol.Auth;
using EchoProtocol.Networking;
using static EchoProtocol.Settings.GameLanguage;

namespace EchoProtocol.Salvage
{
    public sealed partial class SalvageRunState
    {
        [Serializable] private sealed class SavedCrew
        {
            public string user;
            public float currentHealth;
            public int tool,uses,speed,health,stamina,recovery,strength,powerDay,purchases,deathDay;
            public static SavedCrew From(SalvageCrew c)=>new SavedCrew {user=c.User.ToString(),currentHealth=c.SavedHealth,deathDay=c.DeathDay,tool=c.Tool,uses=c.Uses,speed=c.SpeedRank,
                health=c.HealthRank,stamina=c.StaminaRank,recovery=c.RecoveryRank,strength=c.StrengthRank,powerDay=c.PowerDay,purchases=c.PowerPurchases};
            public SalvageCrew Restore()=>new SalvageCrew {User=user??"",SavedHealth=currentHealth,DeathDay=deathDay,Tool=tool,Uses=uses,SpeedRank=speed,HealthRank=health,
                StaminaRank=stamina,RecoveryRank=recovery,StrengthRank=strength,PowerDay=powerDay,PowerPurchases=purchases};
        }
        [Serializable] private sealed class StoredTool { public int tool,uses; public Vector3 position; public Quaternion rotation; }
        private readonly System.Collections.Generic.List<StoredTool> _pendingStoredTools=new();
        [Serializable] private sealed class Checkpoint
        {
            public int rewardStartDays,shopSeed;
            public StoredTool[] storedTools;
            public int version=2,cycle,day,funds,quota,sold,total,next,crew,recovered,lost,seed,shopDay,cartLevel;
            public int demoStartDay;
            public bool demoAssistanceUsed;
            public bool completed,retired;
            public string owner;
            public SalvageCargo[] cargo;
            public string[] cargoOwners;
            public SavedCrew[] players;
            public Vector3[] positions;
            public Quaternion[] rotations;
            public int[] shop;
            public int[] runPurchases;
            public string rulesVersion, rulesJson;
        }
        // Keep upgrade ownership by account even when the next session has a different crew.
        public struct MemberProgress : INetworkStruct
        {
            // Account IDs are UUIDs. Keep the replicated snapshot within Fusion's object size limit.
            public NetworkObjectGuid User;
            public float Health;
            public int Tool,Uses,Speed,MaxHealth,Stamina,Recovery,Strength,PowerDay,Purchases,DeathDay;
            public static MemberProgress From(SalvageCrew c, NetworkObjectGuid user)=>new MemberProgress{User=user,Health=c.SavedHealth,Tool=c.Tool,Uses=c.Uses,Speed=c.SpeedRank,MaxHealth=c.HealthRank,Stamina=c.StaminaRank,Recovery=c.RecoveryRank,Strength=c.StrengthRank,PowerDay=c.PowerDay,Purchases=c.PowerPurchases,DeathDay=c.DeathDay};
            public SalvageCrew Crew()=>new SalvageCrew{User=((Guid)User).ToString("D"),SavedHealth=Health,Tool=Tool,Uses=Uses,SpeedRank=Speed,HealthRank=MaxHealth,StaminaRank=Stamina,RecoveryRank=Recovery,StrengthRank=Strength,PowerDay=PowerDay,PowerPurchases=Purchases,DeathDay=DeathDay};
        }
        [Networked,Capacity(64)] public NetworkArray<MemberProgress> Members=>default;
        private int MemberIndex(NetworkObjectGuid user){for(int i=0;i<Members.Length;i++)if(Members[i].User==user)return i;return -1;}
        private bool HasMember(string user)=>NetworkObjectGuid.TryParse(user,out var key)&&key.IsValid&&MemberIndex(key)>=0;
        private bool CacheCrew(SalvageCrew c)
        {
            if(!NetworkObjectGuid.TryParse(c.User.ToString(),out var user)||!user.IsValid)return false;
            int index=MemberIndex(user);if(index<0)for(int i=0;i<Members.Length;i++)if(!Members[i].User.IsValid){index=i;break;}
            if(index<0)return false;Members.Set(index,MemberProgress.From(c,user));return true;
        }
        private SalvageCrew ResumeCrew(string user)
        {
            int i=NetworkObjectGuid.TryParse(user,out var key)&&key.IsValid?MemberIndex(key):-1;
            var crew=i>=0?Members[i].Crew():new SalvageCrew();
            crew.User=user;
            return crew;
        }
        private string _trustedResumeJson;
        public static string RebindSafeBoundaryOwner(string json)
        {var saved=JsonUtility.FromJson<Checkpoint>(json);saved.owner=AuthSession.CurrentUserId;return JsonUtility.ToJson(saved);}
        private enum SaveStatus { None, Saved, Synced, LocalOnly, SyncFailed, WriteFailed, Unverified, RestoreFailed }
        private SaveStatus _saveStatus;

        public string CheckpointStatus => _saveStatus switch
        {
            SaveStatus.Saved => Choose("Đã lưu tiến độ", "Progress saved"),
            SaveStatus.Synced => Choose("Đã đồng bộ tiến độ", "Progress synced"),
            SaveStatus.LocalOnly => Choose("Đã lưu trên máy. Hãy để trò chơi mở và kiểm tra kết nối để đồng bộ.",
                "Saved locally. Keep the game open and check your connection to sync."),
            SaveStatus.SyncFailed => Choose("Chưa đồng bộ tiến độ. Kiểm tra kết nối.", "Progress could not sync. Check your connection."),
            SaveStatus.WriteFailed => Choose("Không lưu được tiến độ. Kiểm tra dung lượng và quyền ghi.",
                "Could not save progress. Check available storage and write permissions."),
            SaveStatus.Unverified => Choose("Máy chủ chưa xác nhận bản lưu cũ. Bạn có thể thử lại hoặc tạo chuyến mới.",
                "The server has not verified your old save. You can retry or start a new run."),
            SaveStatus.RestoreFailed => Choose("Không thể khôi phục chuyến đã lưu. Kiểm tra kết nối rồi thử lại.",
                "Could not restore the saved run. Check your connection and try again."),
            _ => string.Empty
        };
        public void PrepareSessionExit()
        {
            if(Object==null||!Object.IsValid||!Object.HasStateAuthority)return;
            SaveCheckpoint(true);
            var authority=EchoProtocol.Networking.Authority.MatchAuthorityRuntime.Instance;
            if(!_endSubmitted&&authority!=null&&authority.IsHostBinding)
            {
                bool completed = CompletedRewardLevels > 0;
                authority.QueueMatchResult(completed && Phase != SalvagePhase.Failed ? "WIN" : "LOSE", completed ? 1 : 0);
                _endSubmitted = true;
            }
        }
        private float _checkpointRetryAt;
        public bool CanStartFreshCloudRun {get;private set;}
        private bool _allowFreshCloudRun;
        public void StartFreshCloudRunConfirmed()
        {
            if (Object == null || !Object.HasStateAuthority || !CanStartFreshCloudRun || CloudLoading) return;
            _allowFreshCloudRun = true;
            InitializeSavedRun();
        }
        public bool CheckpointSynced=>Debug.isDebugBuild||_cloudSynced&&_savedRevision==Revision;
        public bool CloudLoading {get;private set;}
        [Networked] public NetworkBool CloudRecoveryRequired {get;private set;}
        public bool CanRetryCloudRecovery => Object.HasStateAuthority && _ledger == null && !CloudLoading;
        private string _approvedCloudState;
        private bool _cloudSaveBusy,_cloudSynced;
        [Networked] private long CloudSequence {get;set;}
        public async void InitializeSavedRun()
        {
            if (Object == null || !Object.IsValid || !Object.HasStateAuthority || CloudLoading || _ledger != null) return;
            CloudLoading = true;
            _saveStatus = SaveStatus.None;
            try
            {
                string path = CheckpointPath;
                string failedMatch = Debug.isDebugBuild ? string.Empty : FailedCheckpointMatch(path);
                var authority = EchoProtocol.Networking.Authority.MatchAuthorityRuntime.Instance;
                var cloud = Debug.isDebugBuild ? default : await authority.LoadSalvageCloudAsync(failedMatch);
                if (Object == null || !Object.IsValid || !Object.HasStateAuthority) return;
                _approvedCloudState = cloud.StateJson;
                if (!TryRestoreCheckpoint())
                {
                    RulesVersion = cloud.RulesVersion ?? string.Empty;
                    RulesJson = cloud.RulesJson ?? (Debug.isDebugBuild ? JsonUtility.ToJson(SalvageRunRules.Day30Defaults()) : string.Empty);
                    StartFreshRun();
                }
                if (cloud.RetirementConfirmed) ClearFailedCheckpointMatch(path, failedMatch);
                CloudRecoveryRequired = false;
            }
            catch (Exception error)
            {
                if (_saveStatus != SaveStatus.Unverified) _saveStatus = SaveStatus.RestoreFailed;
                if (Object != null && Object.IsValid && Object.HasStateAuthority) CloudRecoveryRequired = true;
                Debug.LogWarning("[Salvage] Checkpoint recovery failed: " + error.Message);
            }
            finally{CloudLoading=false;}
        }
        private async void UploadCheckpoint(string json,bool failed)
        {
            if(Debug.isDebugBuild){_trustedResumeJson=json;return;}if(_cloudSaveBusy)return;_cloudSaveBusy=true;
            int savedRevision=Revision;
            try
            {
                var authority=EchoProtocol.Networking.Authority.MatchAuthorityRuntime.Instance;
                if(authority==null||!await authority.SaveSalvageCloudAsync(json,NextCloudSequence(),failed))
                    _saveStatus=SaveStatus.LocalOnly;
                else
                {
                    _cloudSynced=Object!=null&&Object.IsValid&&Revision==savedRevision&&failed==(Phase==SalvagePhase.Failed);
                    _trustedResumeJson=json;_saveStatus=SaveStatus.Synced;
                }
            }
            catch(Exception){_saveStatus=SaveStatus.SyncFailed;}
            finally{_cloudSaveBusy=false;}
        }
        public long NextCloudSequence()=>CloudSequence=System.Math.Max(CloudSequence+1,DateTime.UtcNow.Ticks);
        public string GetFinalCheckpointJson()
        {
            // Pausing mid-day resumes the last safe boundary; it does not bank partial loot or reset the timer for free.
            if(Phase==SalvagePhase.InDay)
            {
                string json=_trustedResumeJson;
                if(!string.IsNullOrEmpty(json))
                {
                    var saved=JsonUtility.FromJson<Checkpoint>(json);
                    saved.rewardStartDays=RewardStartDays;saved.retired=false;
                    saved.demoAssistanceUsed |= DemoAssistanceUsed;
                    return JsonUtility.ToJson(saved);
                }
            }
            return Phase==SalvagePhase.InDay?null:JsonUtility.ToJson(BuildCheckpoint());
        }
        private Checkpoint BuildCheckpoint()
        {
            for(int i=0;i<4;i++)if(Crew[i].User.Length>0)CacheCrew(Crew[i]);
            var list=new System.Collections.Generic.List<SavedCrew>();for(int i=0;i<Members.Length;i++)if(Members[i].User.IsValid)list.Add(SavedCrew.From(Members[i].Crew()));
            var savedPlayers=list.ToArray();
            var data=new Checkpoint {owner=AuthSession.CurrentUserId,cycle=Cycle,day=Day,funds=Funds,quota=Quota,sold=SoldThisCycle,total=TotalSold,
                next=NextSerial,crew=CrewAtCycleStart,recovered=LastDayRecovered,lost=LastDayLost,seed=RunSeed,completed=DayCompleted,
                shopDay=ShopDay,cartLevel=CartPurchaseLevel,cargo=new SalvageCargo[Items.Length],players=savedPlayers,
                positions=new Vector3[Items.Length],rotations=new Quaternion[Items.Length],cargoOwners=new string[Items.Length],shop=new int[6]};
            for(int i=0;i<Items.Length;i++){data.cargo[i]=CheckpointCargo(i,out data.cargoOwners[i]);data.positions[i]=Items[i].Position;data.rotations[i]=Items[i].Rotation;}
            for(int i=0;i<6;i++)data.shop[i]=ShopBought[i];
            data.rulesVersion = RulesVersion.ToString();
            data.rulesJson = RulesJson.ToString();
            data.runPurchases = new int[5];
            for (int i = 0; i < data.runPurchases.Length; i++) data.runPurchases[i] = RunPurchases[i];

            data.retired=IsFinished;data.rewardStartDays=RewardStartDays;data.shopSeed=ShopSeed;data.demoStartDay=DemoStartDay;
            data.demoAssistanceUsed=DemoAssistanceUsed;
            var tools=new System.Collections.Generic.List<StoredTool>(_pendingStoredTools);
            foreach(var pickup in FindObjectsByType<NetworkTeamToolPickup>(FindObjectsSortMode.None))
                if(pickup.Object!=null&&pickup.Object.IsValid&&pickup.Runner==Runner&&pickup.ToolId is >=2 and <=4&&Site.Contains(pickup.transform.position))
                    tools.Add(new StoredTool{tool=pickup.ToolId,uses=pickup.RemainingUses,position=pickup.transform.position,rotation=pickup.transform.rotation});
            foreach(var pickup in FindObjectsByType<EchoProtocol.Tools.Scanner.NetworkToolPickup>(FindObjectsSortMode.None))
                if(pickup.Object!=null&&pickup.Object.IsValid&&pickup.Runner==Runner&&pickup.ToolId is >=2 and <=4&&Site.Contains(pickup.transform.position))
                    tools.Add(new StoredTool{tool=pickup.ToolId,uses=pickup.RemainingUses,position=pickup.transform.position,rotation=pickup.transform.rotation});
            data.storedTools=tools.ToArray();return data;
        }
        private Vector3? SafeStoredPosition(Vector3 point,Quaternion rotation,int definition)
        {
            var size=Site.ScrapSize(definition);var terminal=Site.TerminalPoint.position;
            bool Reserved(Vector3 candidate)
            {
                float margin=Mathf.Max(size.x,size.z)*.5f+1.3f;
                if(Vector2.Distance(new Vector2(candidate.x,candidate.z),new Vector2(terminal.x,terminal.z))<margin)return true;
                if(Site.RandomMap!=null)foreach(var socket in Site.RandomMap.FixedBase.Sockets)
                {
                    var local=Site.RandomMap.FixedBase.transform.InverseTransformPoint(candidate)-socket.Position;
                    var forward=SalvageMapLayout.Direction(socket.Direction);var right=Vector3.Cross(Vector3.up,forward);
                    if(Mathf.Abs(Vector3.Dot(local,forward))<3+margin&&Mathf.Abs(Vector3.Dot(local,right))<socket.Width*.5f+margin)return true;
                }
                return false;
            }
            if(!Reserved(point))return point;
            Physics.SyncTransforms();
            for(int ring=0;ring<5;ring++)for(int n=0;n<24;n++)
            {
                float angle=n*Mathf.PI/12;var candidate=new Vector3(terminal.x+Mathf.Cos(angle)*(4+ring*2),point.y,terminal.z+Mathf.Sin(angle)*(4+ring*2));
                var bounds=new Bounds(candidate+Vector3.up*size.y*.5f,new Vector3(Mathf.Max(size.x,size.z),size.y,Mathf.Max(size.x,size.z)));
                if(Reserved(candidate)||!Site.ContainsCargo(bounds)||Physics.CheckBox(bounds.center,size*.48f,rotation,~0,QueryTriggerInteraction.Ignore))continue;
                return candidate;
            }
            return null; // Preserve overflow in the ledger instead of clipping or deleting it.
        }
        private float _nextStoredCargoRetry;
        private int _storedCargoCursor;
        private void RetryStoredCargo()
        {
            if(_ledger==null||!LocalMapReady||Time.unscaledTime<_nextStoredCargoRetry)return;
            _nextStoredCargoRetry=Time.unscaledTime+1;
            for(int n=0;n<Items.Length;n++)
            {
                int i=(_storedCargoCursor+n)%Items.Length;
                if(Cargo(i).State!=SalvageCargoState.Stored||WorldItems.TryGetValue(i,out var existing)&&existing!=null)continue;
                _storedCargoCursor=(i+1)%Items.Length;
                var point=SafeStoredPosition(Items[i].Position,Items[i].Rotation,Cargo(i).Definition);if(!point.HasValue)return;
                int index=i,serial=Cargo(i).Serial;var rotation=Items[i].Rotation;
                SetCargoPose(i,point.Value,rotation,Vector3.zero);
                Runner.Spawn(Site.ScrapPrefab,point.Value,rotation,null,(_,obj)=>{var s=obj.GetComponent<SalvageScrap>();s.Index=index;s.Serial=serial;});
                _ledger.ReceivingChanged();Publish();return;
            }
        }
        private void RestoreStoredTools()
        {
            if(_pendingStoredTools.Count==0)return;
            NetworkPlayerInteractor spawner=null;
            for(int i=0;i<4;i++)if(Player(i)!=null){spawner=Player(i).GetComponent<NetworkPlayerInteractor>();if(spawner!=null)break;}
            if(spawner==null)return;
            for(int i=_pendingStoredTools.Count-1;i>=0;i--)
            {var t=_pendingStoredTools[i];var point=SafeStoredPosition(t.position,t.rotation,2);if(point.HasValue&&spawner.RestoreSalvageStoredTool(t.tool,t.uses,point.Value,t.rotation))_pendingStoredTools.RemoveAt(i);}
        }
        private int _savedRevision=-1;
        private float _nextSave;
        [Networked] private int RewardStartDays {get;set;}
        [Networked] private int RewardStartLevels {get;set;}
        private string CheckpointPath
        {
            get
            {
                string user=AuthSession.CurrentUserId;
                if(string.IsNullOrEmpty(user))return null;
                using var hash=SHA256.Create();
                string key=BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(user))).Replace("-","");
                return Path.Combine(Application.persistentDataPath,"Salvage",key+".json");
            }
        }
        private static string FailedCheckpointMatch(string path) =>
            path != null && File.Exists(path + ".failed") ? File.ReadAllText(path + ".failed").Trim() : "";

        private static void ClearFailedCheckpointMatch(string path, string acknowledgedMatch)
        {
            try
            {
                if (!string.IsNullOrEmpty(acknowledgedMatch) && FailedCheckpointMatch(path) == acknowledgedMatch)
                    File.Delete(path + ".failed");
            }
            catch (IOException error) { Debug.LogWarning("[Salvage] Could not clear failed checkpoint marker: " + error.Message); }
            catch (UnauthorizedAccessException error) { Debug.LogWarning("[Salvage] Could not clear failed checkpoint marker: " + error.Message); }
        }

        private SalvageCargo CheckpointCargo(int index, out string owner)
        {
            var cargo = Cargo(index);
            owner = "";
            if (cargo.State == SalvageCargoState.Held)
            {
                var pending = Items[index].PendingOwner;
                owner = cargo.Owner >= 0 && Guid.TryParse(Crew[cargo.Owner].User.ToString(), out var user)
                    ? user.ToString("N") : pending.IsValid ? ((Guid)pending).ToString("N") : string.Empty;
                cargo.Owner = -1;
                if (owner.Length == 0) cargo.State = SalvageCargoState.Empty;
            }
            else if (cargo.State is SalvageCargoState.World or SalvageCargoState.PhysicsHeld)
            {
                cargo.State = WorldItems.TryGetValue(index, out var item) && item != null && Site.ContainsCargo(item.WorldBounds)
                    ? SalvageCargoState.Stored : SalvageCargoState.Empty;
                cargo.Owner = cargo.Slot = -1;
            }
            cargo.GripMask = 0;
            return cargo;
        }

        private void RestoreHeldCargo(string user, int seat)
        {
            if (!NetworkObjectGuid.TryParse(user, out var owner) || !owner.IsValid) return;
            bool changed = false;
            for (int i = 0; i < Items.Length; i++)
            {
                var cargo = _ledger.Cargo[i];
                if (cargo.State != SalvageCargoState.Held || cargo.Owner >= 0 || Items[i].PendingOwner != owner) continue;
                cargo.Owner = seat;
                _ledger.Cargo[i] = cargo;
                changed = true;
            }
            if (changed) { _ledger.ReceivingChanged(); Publish(); }
        }
        private void SaveCheckpoint(bool force=false)
        {
            if(!Runner.IsServer||NetworkBootstrap.IsHostMigrationReconciliationPending||Time.unscaledTime<_checkpointRetryAt)return;
            if(_ledger==null||Phase==SalvagePhase.DaySummary&&SoldThisCycle<Quota||Phase==SalvagePhase.InDay||(!force&&((_savedRevision==Revision&&(Debug.isDebugBuild||_cloudSynced))||Time.unscaledTime<_nextSave)))return;
            string path=CheckpointPath;if(path==null)return;
            try
            {
                if (IsFinished)
                {
                    _nextSave = Time.unscaledTime + 5;
                    if (_savedRevision != Revision) _cloudSynced = false;
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    var authority = EchoProtocol.Networking.Authority.MatchAuthorityRuntime.Instance;
                    if (authority != null && authority.MatchId != Guid.Empty && _savedRevision != Revision)
                        File.WriteAllText(path + ".failed", authority.MatchId.ToString("D"));
                    if (File.Exists(path)) File.Delete(path);
                    if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
                    if(!Debug.isDebugBuild&&!_cloudSynced)UploadCheckpoint(GetFinalCheckpointJson(), Phase==SalvagePhase.Failed);
                    _savedRevision = Revision;
                    return;
                }
                var data=BuildCheckpoint();
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                if(_savedRevision!=Revision)_cloudSynced=false;
                string json=JsonUtility.ToJson(data);File.WriteAllText(path+".tmp",json);
                UploadCheckpoint(json,false);
                if(File.Exists(path))File.Replace(path+".tmp",path,path+".bak");else File.Move(path+".tmp",path);
                _savedRevision=Revision;_nextSave=Time.unscaledTime+5;_saveStatus=SaveStatus.Saved;
            }
            catch(Exception e){_saveStatus=SaveStatus.WriteFailed;Debug.LogWarning("[Salvage] Checkpoint write failed: "+e.Message);_checkpointRetryAt=Time.unscaledTime+5;}
        }
        private bool TryRestoreCheckpoint()
        {
            string path=CheckpointPath;if(path==null)return false;
            if(_approvedCloudState!=null)
            {
                // The server response replaces local input, including edited or corrupt files.
                if (_allowFreshCloudRun)
                {
                    if (File.Exists(path)) File.Copy(path, path + ".local-recovery", true);
                    return false;
                }
                if(string.IsNullOrEmpty(_approvedCloudState))
                {
                    if(File.Exists(path)&&!_allowFreshCloudRun && FailedCheckpointMatch(path).Length == 0){CanStartFreshCloudRun=true;_saveStatus=SaveStatus.Unverified;throw new InvalidDataException("Local checkpoint is not verified by the server.");}
                    // Retain unverified legacy data for manual recovery, never upload it as trusted progress.
                    if(File.Exists(path))File.Copy(path,path+".unverified-local",true);
                    return false;
                }
            }
            bool found=false;
            foreach(string file in _approvedCloudState!=null?new[]{path}:new[]{path,path+".bak"})
            {
                if(_approvedCloudState==null&&!File.Exists(file))continue;
                found=true;
                try
                {
                    var d=JsonUtility.FromJson<Checkpoint>(_approvedCloudState??File.ReadAllText(file));
                    if(d!=null&&d.retired)return false;
                    if(d==null||(d.version!=1&&d.version!=2)||d.owner!=AuthSession.CurrentUserId||d.cargo?.Length!=SalvageLedger.Capacity
                        ||(d.cargoOwners != null && d.cargoOwners.Length != 0 && d.cargoOwners.Length != SalvageLedger.Capacity)
                        ||d.players==null||d.positions?.Length!=SalvageLedger.Capacity||d.rotations?.Length!=SalvageLedger.Capacity||d.shop?.Length!=6)
                        throw new InvalidDataException("Invalid checkpoint format");
                    if(d.version==1)
                    {
                        int oldCycle=d.cycle,oldDay=d.day;
                        d.cycle=checked((oldCycle-1)*3+oldDay+(d.completed?1:0));d.day=1;
                        d.quota=SalvageLedger.QuotaFor(d.cycle,d.crew);
                        d.sold=0;d.completed=false;d.shopDay=0;d.cartLevel=0;
                        foreach(var member in d.players){member.powerDay=0;if(member.currentHealth<=0)member.currentHealth=10;}
                    }
                    var rules = string.IsNullOrEmpty(d.rulesJson) ? new SalvageRunRules() : JsonUtility.FromJson<SalvageRunRules>(d.rulesJson);
                    if (d.runPurchases == null || d.runPurchases.Length == 0)
                    {
                        d.runPurchases = new int[5];
                        for (int i = 0; i < d.runPurchases.Length; i++) d.runPurchases[i] = d.shop[i + 1];
                        if (d.cartLevel > 0 || Array.Exists(d.cargo, c => c.Definition == SalvageLedger.CartDefinition
                            && c.State == SalvageCargoState.Stored))
                            d.runPurchases[4] = Math.Max(1, d.runPurchases[4]);
                    }
                    if (d.runPurchases.Length != 5) throw new InvalidDataException("Invalid run purchase counts");
                    for (int i = 0; i < d.runPurchases.Length; i++)
                        if (d.runPurchases[i] < 0 || d.runPurchases[i] > rules.runLimits[i])
                            throw new InvalidDataException("Invalid run purchase count");
                    if (d.quota != rules.Quota(d.cycle, d.crew)) throw new InvalidDataException("Invalid run quota");
                    var ledger=new SalvageLedger(d.crew, rules);
                    ledger.Restore(SalvagePhase.Base,d.cycle,d.day,d.funds,d.quota,d.sold,d.total,d.next,d.crew,d.completed,1,d.recovered,d.lost);
                    foreach(var c in d.cargo)if(c.Definition<0||c.Definition>=SalvageLedger.Types.Length||c.Integrity<0||c.Integrity>100)
                        throw new InvalidDataException("Invalid cargo");
                    var ids=new System.Collections.Generic.HashSet<int>();
                    var slots = new System.Collections.Generic.HashSet<(Guid, int)>();
                    for(int i=0;i<d.cargo.Length;i++)
                    {
                        var c=d.cargo[i];var point=d.positions[i];var q=d.rotations[i];
                        if(!Enum.IsDefined(typeof(SalvageCargoState),c.State)||c.BaseValue<0||c.BaseValue>10000000
                            ||!float.IsFinite(point.x)||!float.IsFinite(point.y)||!float.IsFinite(point.z)
                            ||!float.IsFinite(q.x)||!float.IsFinite(q.y)||!float.IsFinite(q.z)||!float.IsFinite(q.w)
                            ||(c.State is SalvageCargoState.Stored or SalvageCargoState.Held)&&(c.Serial<=0||c.Serial>=d.next||!ids.Add(c.Serial)))throw new InvalidDataException("Invalid cargo snapshot");
                        if (c.State == SalvageCargoState.Held && (d.cargoOwners?.Length != SalvageLedger.Capacity
                            || !Guid.TryParse(d.cargoOwners[i], out var owner) || c.Slot < 0 || c.Slot >= SalvageLedger.ScrapSlots
                            || !slots.Add((owner, c.Slot)) || !SalvageLedger.Types[c.Definition].Pocketable))
                            throw new InvalidDataException("Invalid carried cargo snapshot");
                    }
                    var users=new System.Collections.Generic.HashSet<Guid>();
                    foreach(var player in d.players)if(player==null||!Guid.TryParse(player.user,out var member)||member==Guid.Empty||!users.Add(member)
                        ||player.speed<0||player.speed>3||player.recovery<0||player.recovery>3||player.strength<0||player.strength>3
                        ||!float.IsFinite(player.currentHealth)||player.currentHealth<0||player.health<0||player.stamina<0||player.tool<0||player.tool>4||player.uses<0||player.uses>3
                        ||player.purchases<0||player.purchases>2)throw new InvalidDataException("Invalid crew snapshot");
                    foreach(int stock in d.shop)if(stock<0||stock>4)throw new InvalidDataException("Invalid stock snapshot");
                    RunSeed = d.seed;ShopSeed=d.shopSeed==0?d.seed:d.shopSeed;
                    _pendingStoredTools.Clear();
                    if(d.storedTools!=null)foreach(var t in d.storedTools){if(t==null||t.tool is <2 or >4||t.uses<1||t.uses>3||!float.IsFinite(t.position.x)||!float.IsFinite(t.position.y)||!float.IsFinite(t.position.z)||!Site.Contains(t.position))throw new InvalidDataException("Invalid stored tool");_pendingStoredTools.Add(t);}
                    RulesVersion = d.rulesVersion ?? string.Empty;
                    RulesJson = d.rulesJson ?? string.Empty;
                    for (int i = 0; i < d.runPurchases.Length; i++) RunPurchases.Set(i, d.runPurchases[i]);
                    if (Site.RandomMap != null) PrepareMap(d.cycle, d.day);
                    _ledger=ledger;RunId=Guid.NewGuid().ToString("N");
                    for(int i=0;i<d.cargo.Length;i++)
                    {
                        var c=d.cargo[i];
                        if(c.State is not (SalvageCargoState.Stored or SalvageCargoState.Held))c.State=SalvageCargoState.Empty;
                        c.Owner = -1;
                        c.GripMask = 0;
                        if (c.State == SalvageCargoState.Stored && d.cargoOwners?.Length != SalvageLedger.Capacity) c.Delivered = true;
                        _ledger.Cargo[i]=c;
                    }
                    Publish();
                    for(int i=0;i<Members.Length;i++)Members.Set(i,default);
                    foreach(var saved in d.players)if(saved!=null&&!string.IsNullOrEmpty(saved.user))CacheCrew(saved.Restore());
                    for(int i=0;i<4;i++)Crew.Set(i,default);
                    ShopDay=d.shopDay;CartPurchaseLevel=d.cartLevel;for(int i=0;i<6;i++)ShopBought.Set(i,d.shop[i]);
                    for(int i=0;i<d.cargo.Length;i++)if(Cargo(i).State is SalvageCargoState.Stored or SalvageCargoState.Held)
                    {
                        int index=i,serial=Cargo(i).Serial;
                        var point = d.positions[i];
                        var rotation = d.rotations[i];
                        if (Cargo(i).State == SalvageCargoState.Held)
                        {
                            var item = Items[i];
                            item.PendingOwner = Guid.Parse(d.cargoOwners[i]);
                            Items.Set(i, item);
                        }
                        if (!Site.Contains(point))
                        {
                            point = Site.ReturnPoint.position + Vector3.up * .15f + new Vector3((i % 8 - 3.5f) * .65f, 0, (i / 8 % 4) * .65f);
                            rotation = Quaternion.identity;
                        }
                        if(Cargo(i).State==SalvageCargoState.Stored)
                        {
                            var safe=SafeStoredPosition(point,rotation,Cargo(i).Definition);
                            if(!safe.HasValue){SetCargoPose(i,point,rotation,Vector3.zero);continue;}
                            point=safe.Value;
                        }
                        SetCargoPose(i,point,rotation,Vector3.zero);
                        Runner.Spawn(Site.ScrapPrefab,point,rotation,null,(_,obj)=>
                        {var scrap=obj.GetComponent<SalvageScrap>();scrap.Index=index;scrap.Serial=serial;});
                    }
                    RewardStartDays=SalvageLedger.CompletedLevelsFor(Cycle,Day,DayCompleted,SoldThisCycle,Quota);
                    RewardStartLevels=SalvageLedger.CompletedLevelsFor(Cycle,Day,DayCompleted,SoldThisCycle,Quota);
                    DemoStartDay=d.demoStartDay;
                    DemoAssistanceUsed=d.demoAssistanceUsed || d.demoStartDay > 0;
                    _trustedResumeJson=_approvedCloudState;RefreshCrew();SpawnStations();
                    return true;
                }
                catch(Exception e){if(_ledger!=null)throw new InvalidOperationException("Checkpoint restoration failed.",e);Debug.LogWarning("[Salvage] Checkpoint read failed: "+e.Message);}
            }
            if (found)
            {
                CanStartFreshCloudRun = _approvedCloudState != null;
                throw new InvalidDataException("No valid checkpoint snapshot could be read.");
            }
            return false;
        }
        private void OnApplicationQuit()=>PrepareSessionExit();
    }
}
