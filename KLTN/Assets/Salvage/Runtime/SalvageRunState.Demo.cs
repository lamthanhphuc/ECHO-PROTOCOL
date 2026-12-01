using System;
using System.Linq;
using EchoProtocol.Auth;
using Fusion;
using UnityEngine;
using UnityEngine.AI;
using static EchoProtocol.Settings.GameLanguage;

namespace EchoProtocol.Salvage
{
    public sealed partial class SalvageRunState
    {
        [Networked] private int DemoStartDay { get; set; }

        internal bool CanOpenDemoCommands => Object != null && Object.IsValid && Object.HasStateAuthority
            && Runner.IsServer && AuthSession.IsAuthenticated;

        internal string ExecuteDemoCommand(string input)
        {
            if (!CanOpenDemoCommands || !TryActor(Runner.LocalPlayer, out var player) || _ledger == null
                || IsFinished || IsOpeningBlocked || CloudLoading || CloudRecoveryRequired || _departurePending)
                return Choose("Hiện chưa thể chạy lệnh.", "Commands are unavailable right now.");

            var words = input.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 2 && words[0] == "day" && int.TryParse(words[1], out int day) && day >= 2 && day <= 10000)
                return StartDemoDay(day);
            if (words.Length == 2 && words[0] == "quota" && words[1] == "near")
            {
                if (DemoStartDay > 0 && Phase == SalvagePhase.Base && !CheckpointSynced)
                    return Choose(SavePendingFeedback, "Wait for the new day to sync before changing its sales.");
                if (!_ledger.BringSalesNearQuota())
                    return Choose("Doanh thu đã sát hoặc vượt chỉ tiêu.", "Sales are already at or near the target.");
                Publish();
                return Choose("Còn thiếu $1. Hãy bán một món tại căn cứ.", "One dollar to go. Sell an item at base.");
            }
            if (words.Length == 3 && words[0] == "cargo" && int.TryParse(words[2], out int count) && count >= 1 && count <= 8)
                return SpawnDemoCargo(words[1], count, player.transform.position);
            if (words.Length == 3 && words[0] == "enemy" && words[1] == "spawn" && words[2] is "flyer" or "walker")
                return SpawnDemoMinion(words[2] == "flyer", player.transform.position);

            return Choose("Lệnh không hợp lệ. Xem cú pháp ở trên.", "Invalid command. See the syntax above.");
        }

        private string StartDemoDay(int day)
        {
            if (Phase != SalvagePhase.Base || Cycle != 1 || DemoStartDay != 0 || RewardStartDays != 0
                || DayCompleted || SoldThisCycle != 0 || !AllCrewAtBase())
                return Choose("Chỉ đặt ngày ở căn cứ trước khi bắt đầu ngày 1 hoặc bán hàng.",
                    "Set the day at base before leaving or making a sale on day 1.");

            int crew = Mathf.Clamp(ConnectedCrew(), 1, 4);
            _ledger.Restore(SalvagePhase.Base, day, 1, Funds, _ledger.RunQuota(day, crew), 0, TotalSold,
                NextSerial, crew, false, Revision + 1, 0, 0);
            DemoStartDay = day;
            Publish();
            SaveCheckpoint(true);
            return Choose($"Đã đặt ngày {day}. Dùng Terminal để khởi hành.", $"Set day {day}. Depart using the terminal.");
        }

        private string SpawnDemoCargo(string cargo, int count, Vector3 origin)
        {
            if (Phase != SalvagePhase.InDay || !LocalMapReady)
                return Choose("Chỉ tạo hàng trong ngày đang chạy.", "Cargo can only spawn during an active day.");
            var definitions = Enumerable.Range(0, SalvageLedger.CartDefinition)
                .Where(i => Site.CanTransport(i) && MatchesDemoCargo(i, cargo)).ToArray();
            var anchors = Site.ScrapSpawns.Where(anchor => anchor != null)
                .OrderBy(anchor => (anchor.position - origin).sqrMagnitude).ToArray();
            if (definitions.Length == 0)
                return Choose("Không tìm thấy mã vật phẩm phù hợp.", "No matching cargo fits this map.");
            int spawned = 0;
            while (spawned < count)
            {
                bool placed = false;
                foreach (int definition in definitions)
                {
                    if (!TryFindCargoSpawn(anchors, 0, definition, out var position)) continue;
                    int value = Mathf.RoundToInt(SalvageLedger.Types[definition].MinValue * SalvageLedger.LootScale(Cycle));
                    if (!TrySpawnWorldCargo(definition, value, position, out _)) break;
                    placed = true;
                    spawned++;
                    break;
                }
                if (!placed) break;
            }
            return Choose($"Đã tạo {spawned}/{count} món. Điểm đặt phải trống và có đường vận chuyển.",
                $"Spawned {spawned}/{count}. Cargo needs clear space and a valid route.");
        }

        private static bool MatchesDemoCargo(int definition, string cargo)
        {
            var type = SalvageLedger.Types[definition];
            return cargo switch
            {
                "small" => type.Pocketable,
                "medium" => !type.Pocketable && SalvageLedger.MinimumLevel(definition) == 1,
                "large" => SalvageLedger.MinimumLevel(definition) >= 3,
                _ => (int.TryParse(cargo, out int id) && id == definition)
                    || string.Equals(type.Visual, cargo, StringComparison.OrdinalIgnoreCase)
            };
        }

        private string SpawnDemoMinion(bool flyer, Vector3 origin)
        {
            if (Phase != SalvagePhase.InDay || !LocalMapReady || Site.RandomMap == null)
                return Choose("Chỉ tạo minion trong ngày đang chạy.", "Minions can only spawn during an active day.");

            int variant = flyer ? 0 : 1; // Authored Salvage_Minion_0 and Salvage_Minion_1.
            int firstSlot = ConfiguredMainEnemyCount();
            int endSlot = firstSlot + ConfiguredMinionCount();
            int slot = firstSlot;
            float farthest = -1;
            NetworkObject replace = null;
            for (int candidate = firstSlot; candidate < endSlot; candidate++)
            {
                if (!EnemyIds[candidate].IsValid || !Runner.TryFindObject(EnemyIds[candidate], out var existing))
                { slot = candidate; replace = null; break; }
                float distance = (existing.transform.position - origin).sqrMagnitude;
                if (distance <= farthest) continue;
                farthest = distance;
                slot = candidate;
                replace = existing;
            }

            var prefabs = Site.MinionPrefabs;
            if (prefabs == null || variant >= prefabs.Length || prefabs[variant] == null
                || !NavMesh.SamplePosition(Site.CrewPosition(0), out var baseNav, 3f, NavMesh.AllAreas))
                return Choose("Thiếu prefab hoặc đường đi của minion.", "The minion prefab or navigation is unavailable.");
            var path = new NavMeshPath();
            foreach (var anchor in Site.RandomMap.NavigationSamples.OrderBy(t => (t.position - origin).sqrMagnitude))
            {
                if (!NavMesh.SamplePosition(anchor.position, out var nav, 2f, NavMesh.AllAreas) || EnemySafe(nav.position)
                    || Vector3.Distance(origin, nav.position) < 6f
                    || Physics.CheckCapsule(nav.position + Vector3.up * .5f, nav.position + Vector3.up, .4f,
                        ~0, QueryTriggerInteraction.Ignore)
                    || !NavMesh.CalculatePath(baseNav.position, nav.position, NavMesh.AllAreas, path)
                    || path.status != NavMeshPathStatus.PathComplete) continue;

                NetworkObject enemy = Runner.Spawn(prefabs[variant], nav.position, Quaternion.identity, null);
                if (enemy == null) break;
                if (replace != null) Runner.Despawn(replace);
                EnemyIds.Set(slot, enemy.Id);
                return flyer ? Choose("Đã tạo minion bay.", "Flying minion spawned.")
                    : Choose("Đã tạo minion đi bộ.", "Walking minion spawned.");
            }
            return Choose("Không tìm được điểm spawn hợp lệ ngoài căn cứ.", "No clear spawn point found outside base.");
        }
    }
}
