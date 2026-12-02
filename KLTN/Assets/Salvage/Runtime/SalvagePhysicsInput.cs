using UnityEngine;
using UnityEngine.InputSystem;
using EchoProtocol.Networking;

namespace EchoProtocol.Salvage
{
    // Lives on the existing HUD, scoped to Salvage. Existing Field Scanner/tool bindings stay intact.
    public sealed class SalvagePhysicsInput : MonoBehaviour
    {
        private bool _mouseGrip;
        private float _adjustAt;
        private float _tabAt = -1f;
        private void Update()
        {
            var run=SalvageRunState.Instance;
            if(run==null||run.Object==null||!run.Object.IsValid)return;
            int seat=run.Seat(run.Runner.LocalPlayer);var player=run.Player(seat);if(seat<0||player==null)return;
            var mouse=Mouse.current;var keyboard=Keyboard.current;int held=run.PhysicsHeldIndex(seat);
            var playerPosition = player.transform.position;
            bool canUseScanner = run.CanUseScanner(playerPosition);
            if (!canUseScanner) _tabAt = -1f;
            if(PlayerInteractionControlLock.IsGameplayInputBlocked(player.gameObject))
            {
                if (held >= 0) run.Request(SalvageCommand.Release);
                if (_tabAt >= 0f && keyboard != null && !keyboard.tabKey.isPressed)
                {
                    run.Request(SalvageCommand.Scanner, 0);
                    _tabAt = -1f;
                }
                _mouseGrip = false;
                return;
            }
            bool scannerOpen = run.IsScannerOpen(seat, playerPosition);
            if (!canUseScanner && keyboard != null && keyboard.tabKey.wasPressedThisFrame)
                EchoProtocol.UI.GameUIFeedback.Instance.Toast(SalvageRunState.FeedbackText(SalvageRunState.ScannerUnavailableFeedback));
            if (canUseScanner && keyboard != null && keyboard.tabKey.wasPressedThisFrame)
            {
                _tabAt = scannerOpen ? -1f : Time.unscaledTime;
                run.Request(SalvageCommand.Scanner, scannerOpen ? 0 : 1);
            }
            if (_tabAt >= 0f && keyboard != null && keyboard.tabKey.wasReleasedThisFrame)
            {
                if (Time.unscaledTime - _tabAt >= .25f) run.Request(SalvageCommand.Scanner, 0);
                _tabAt = -1f;
            }
            if (scannerOpen) return;
            if(mouse!=null&&_mouseGrip&&!mouse.leftButton.isPressed)
            {run.Request(SalvageCommand.Release);_mouseGrip=false;}
            if(held>=0)
            {
                if(mouse!=null&&Time.unscaledTime>=_adjustAt&&Mathf.Abs(mouse.scroll.ReadValue().y)>.01f)
                {
                    int step=mouse.scroll.ReadValue().y>0?1:-1;bool rotate=mouse.rightButton.isPressed;
                    bool pitch=keyboard!=null&&keyboard.leftShiftKey.isPressed;
                    run.AdjustGrip(run.Crew[seat].GripDistance+(rotate?0:step*.2f),rotate&&!pitch?step:0,rotate&&pitch?step:0);_adjustAt=Time.unscaledTime+.1f;
                }
            }
            else if (mouse != null && mouse.leftButton.wasPressedThisFrame && AimedGripCargo() is { } scrap)
            {
                run.Request(SalvageCommand.Grab, scrap.Index, scrap.Serial);
                _mouseGrip = true;
            }
            else if(mouse!=null&&!mouse.leftButton.isPressed)_mouseGrip=false;
        }

        internal static SalvageScrap AimedGripCargo()
        {
            var camera = SalvagePresentation.ViewCamera;
            if (camera == null || !Physics.Raycast(camera.transform.position, camera.transform.forward, out var hit, 3.5f,
                    ~0, QueryTriggerInteraction.Ignore)) return null;
            var scrap = hit.collider.GetComponentInParent<SalvageScrap>();
            return scrap != null && scrap.CanGrip ? scrap : null;
        }
    }
}
