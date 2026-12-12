using System;
using System.IO;
using System.Linq;
using EchoProtocol.AI.Minions;
using EchoProtocol.Gameplay;
using EchoProtocol.Networking;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

public sealed class ExportUnityBalanceDefaults : IPostprocessBuildWithReport
{
    public int callbackOrder => 0;

    public void OnPostprocessBuild(BuildReport report)
    {
        if (report.summary.result != BuildResult.Succeeded) return;
        Export(report.summary.outputPath.TrimEnd('/', '\\') + ".balance-defaults.json");
    }

    public static void Export(string output)
    {
        var maps = new[] { "SciFi", "Scene_A", "Scene_B" }.Where(map =>
            EditorBuildSettings.scenes.Any(scene => scene.enabled && scene.path == $"Assets/Scenes/{map}.unity")).ToArray();
        if (maps.Length == 0) return;
        var player = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/PlayerNetwork.prefab");
        var creep = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Resources/PF_CreepMinionNetwork.prefab");
        var movement = player != null ? player.GetComponentInChildren<NetworkPlayerMovement>(true) : null;
        var life = player != null ? player.GetComponentInChildren<NetworkPlayerLifeState>(true) : null;
        var minion = creep != null ? creep.GetComponentInChildren<CreepMinionRuntime>(true) : null;
        if (movement == null || life == null || minion == null)
        {
            Debug.LogWarning("Unity balance defaults export skipped because the player or minion prefab is missing.");
            return;
        }
        var speed = new SerializedObject(movement);
        var health = new SerializedObject(life);
        var enemy = new SerializedObject(minion);
        var baseValues = new DefaultsProfile
        {
            maxHealth = health.FindProperty("_maximumHealth").floatValue,
            walkSpeed = speed.FindProperty("_walkSpeed").floatValue,
            sprintSpeed = speed.FindProperty("_sprintSpeed").floatValue,
            maxStamina = speed.FindProperty("_maxStamina").floatValue,
            roamSpeed = enemy.FindProperty("roamSpeed").floatValue,
            trackSpeed = enemy.FindProperty("trackSpeed").floatValue,
        };
        var difficulties = Enum.GetValues(typeof(MatchDifficulty)).Cast<MatchDifficulty>();
        var manifest = new DefaultsManifest
        {
            gameVersion = PlayerSettings.bundleVersion,
            profiles = maps.SelectMany(map => difficulties.Select(difficulty => BuildProfile(map, difficulty, baseValues))).ToArray()
        };
        File.WriteAllText(output, JsonUtility.ToJson(manifest, true));
    }

    private static DefaultsProfile BuildProfile(string map, MatchDifficulty difficulty, DefaultsProfile baseValues)
    {
        var profile = MatchDifficultyProfiles.Get(difficulty);
        return new DefaultsProfile
        {
            mapId = map,
            difficulty = difficulty.ToString().ToUpperInvariant(),
            maxHealth = baseValues.maxHealth,
            walkSpeed = baseValues.walkSpeed,
            sprintSpeed = baseValues.sprintSpeed,
            maxStamina = map == "Scene_B" ? NetworkPlayerMovement.PurgeDefaultMaxStamina : baseValues.maxStamina,
            roamSpeed = baseValues.roamSpeed,
            trackSpeed = baseValues.trackSpeed,
            patrolSpeed = profile.PatrolSpeed,
            chaseSpeed = profile.ChaseSpeed,
            detectionSeconds = profile.DetectionDurationSeconds,
            searchSeconds = profile.SearchDurationSeconds,
            hearingMultiplier = profile.HearingRangeMultiplier,
            specialCooldownSeconds = profile.SpecialEncounterCooldownSeconds,
            zone1Minions = profile.Zone1MinionCap,
            zone2Minions = profile.Zone2MinionCap,
            zone3Minions = profile.Zone3MinionCap,
            toolsPerZone = profile.TeamToolsPerZone,
            revivesPerZone = profile.MaximumRevivesPerZone
        };
    }

    [Serializable] private sealed class DefaultsManifest
    {
        public string schema = "UNITY_BALANCE_DEFAULTS_V1";
        public string gameVersion;
        public DefaultsProfile[] profiles;
    }

    [Serializable] private sealed class DefaultsProfile
    {
        public string mapId;
        public string difficulty;
        public float maxHealth, walkSpeed, sprintSpeed, maxStamina, roamSpeed, trackSpeed;
        public float patrolSpeed, chaseSpeed, detectionSeconds, searchSeconds, hearingMultiplier, specialCooldownSeconds;
        public int zone1Minions, zone2Minions, zone3Minions, toolsPerZone, revivesPerZone;
    }
}
