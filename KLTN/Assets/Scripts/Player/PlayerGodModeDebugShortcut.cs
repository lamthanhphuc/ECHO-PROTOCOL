#if UNITY_EDITOR || DEVELOPMENT_BUILD || UNITY_STANDALONE_WIN
using EchoProtocol.Networking;
using UnityEngine;
using UnityEngine.InputSystem;

public sealed class PlayerGodModeDebugShortcut : MonoBehaviour
{
    [RuntimeInitializeOnLoadMethod(
        RuntimeInitializeLoadType.AfterSceneLoad)]
    private static void Install()
    {
        if (FindAnyObjectByType<PlayerGodModeDebugShortcut>() != null)
        {
            return;
        }

        var shortcut =
            new GameObject("Player God Mode Debug Shortcut");

        DontDestroyOnLoad(shortcut);

        shortcut.AddComponent<
            PlayerGodModeDebugShortcut>();
    }

    private void Update()
    {
#if !UNITY_EDITOR && !DEVELOPMENT_BUILD
        if (EchoProtocol.Networking.Authority.MatchAuthorityRuntime.Instance?.CanRequestReleaseMatchCheats != true)
        {
            EchoProtocol.UI.HUD.HUD3DWorldMarker.ShowDebugAlienDirection = false;
            EchoProtocol.UI.HUD.HUD3DWorldMarker.ShowDebugStalkerDirection = false;
            return;
        }
#endif

        var keyboard =
            Keyboard.current;

        if (keyboard == null)
        {
            return;
        }

        bool ctrl =
            keyboard.leftCtrlKey.isPressed
            || keyboard.rightCtrlKey.isPressed;

        bool shift =
            keyboard.leftShiftKey.isPressed
            || keyboard.rightShiftKey.isPressed;

        if (!ctrl || !shift)
        {
            return;
        }

        if (keyboard.tKey.wasPressedThisFrame)
        {
            if (!PlayerInteractionControlLock.HasModal
                && !(UnityEngine.EventSystems.EventSystem.current != null
                    && UnityEngine.EventSystems.EventSystem.current.currentSelectedGameObject != null
                    && UnityEngine.EventSystems.EventSystem.current.currentSelectedGameObject.GetComponentInParent<UnityEngine.UI.InputField>() != null))
            {
                NetworkMatchState.Instance?.RequestDebugToggleEscortSpeed();
            }
            return;
        }

        NetworkPlayerLifeState localLife =
            FindLocalLifeState();

        if (localLife == null)
        {
            return;
        }

        if (keyboard.gKey.wasPressedThisFrame)
        {
            if (localLife.DebugGodMode)
            {
                EchoProtocol.UI.HUD.HUD3DWorldMarker.ShowDebugAlienDirection = false;
                EchoProtocol.UI.HUD.HUD3DWorldMarker.ShowDebugStalkerDirection = false;
            }

            localLife.RequestDebugGodModeToggle();
            return;
        }

        if (!localLife.DebugGodMode)
        {
            EchoProtocol.UI.HUD.HUD3DWorldMarker.ShowDebugAlienDirection = false;
            EchoProtocol.UI.HUD.HUD3DWorldMarker.ShowDebugStalkerDirection = false;
            return;
        }

        if (keyboard.digit1Key.wasPressedThisFrame)
        {
            localLife.RequestDebugTeamTool(
                LobbyPlayerState.FieldScannerToolId);
            return;
        }

        if (keyboard.digit2Key.wasPressedThisFrame)
        {
            localLife.RequestDebugTeamTool(
                LobbyPlayerState.NoiseMakerToolId);
            return;
        }

        if (keyboard.digit3Key.wasPressedThisFrame)
        {
            localLife.RequestDebugTeamTool(
                LobbyPlayerState.FirstAidKitToolId);
            return;
        }

        if (keyboard.digit4Key.wasPressedThisFrame)
        {
            localLife.RequestDebugTeamTool(
                LobbyPlayerState.DoorJammerToolId);
            return;
        }

        if (keyboard.digit5Key.wasPressedThisFrame)
        {
            localLife.RequestDebugTeamTool(
                LobbyPlayerState.CoreStabilizerToolId);
            return;
        }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        if (keyboard.digit9Key.wasPressedThisFrame)
#else
        if (keyboard.rightBracketKey.wasPressedThisFrame)
#endif
        {
            EchoProtocol.UI.HUD.HUD3DWorldMarker.ShowDebugStalkerDirection =
                !EchoProtocol.UI.HUD.HUD3DWorldMarker.ShowDebugStalkerDirection;
            return;
        }

        var hunt = AlienHuntMission.Instance;
        var match = NetworkMatchState.Instance;
        if (hunt == null || !hunt.Ready || match == null) return;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        if (keyboard.digit8Key.wasPressedThisFrame)
#else
        if (keyboard.leftBracketKey.wasPressedThisFrame)
#endif
        {
            EchoProtocol.UI.HUD.HUD3DWorldMarker.ShowDebugAlienDirection =
                !EchoProtocol.UI.HUD.HUD3DWorldMarker.ShowDebugAlienDirection;
            return;
        }
        if (keyboard.digit6Key.wasPressedThisFrame)
        {
            match.RequestDebugHuntItem(HuntKind.Meat);
        }
        else if (keyboard.digit7Key.wasPressedThisFrame)
        {
            match.RequestDebugHuntItem(HuntKind.Jerrycan);
        }
    }

    private static NetworkPlayerLifeState FindLocalLifeState()
    {
        var lifeStates =
            FindObjectsByType<NetworkPlayerLifeState>(
                FindObjectsInactive.Exclude);

        foreach (var lifeState in lifeStates)
        {
            if (lifeState != null
                && lifeState.Object != null
                && lifeState.Object.IsValid
                && lifeState.Object.HasInputAuthority)
            {
                return lifeState;
            }
        }

        return null;
    }
}
#endif
