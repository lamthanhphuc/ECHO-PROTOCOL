using UnityEngine;
using static EchoProtocol.Settings.GameLanguage;

namespace EchoProtocol.Networking
{
    public sealed class AlienHuntFurnace : MonoBehaviour, IInteractable
    {
        [SerializeField] private int index;
        [SerializeField] private Transform pan;
        [SerializeField] private Material flameMaterial;
        private AlienHuntFurnaceEffects effects;
        public int Index => index;
        public Transform Pan => pan;
        public void Configure(int id, Transform anchor) { index = id; pan = anchor; }
        public void ConfigureEffects(Material material) { flameMaterial = material; }
        private void Start()
        { effects = gameObject.AddComponent<AlienHuntFurnaceEffects>(); effects.Initialize(flameMaterial); }
        private void LateUpdate()
        {
            var mission = AlienHuntMission.Instance;
            if (!effects) return;
            if (!mission || !mission.Ready) { effects.ResetPresentation(); return; }
            effects.Present(mission.ReadFurnace(index), Time.deltaTime);
        }
        private void OnDisable() { if (effects) effects.ResetPresentation(); }
        public bool OilVisible => effects && effects.OilVisible;
        public bool FireVisible => effects && effects.FireVisible;
        public string InteractionPrompt
        {
            get
            {
                var mission = AlienHuntMission.Instance;
                if (!mission || !mission.Ready) return ActionPrompt;
                return "[" + mission.ReadFurnace(index).BurnedCount + "/" + AlienHuntMission.FurnaceCapacity + "] " + ActionPrompt;
            }
        }
        private string ActionPrompt
        {
            get
            {
                var m = AlienHuntMission.Instance;
                if (!m || !m.Ready) return Choose("Đang chuẩn bị lò đốt", "Preparing the furnace");
                var state = m.ReadFurnace(index);
                if (state.BurnedCount >= AlienHuntMission.FurnaceCapacity) return Choose("Lò đã đốt đủ Alien non", "Furnace target reached");
                if (state.BurnRemaining > 0)
                {
                    int seconds = Mathf.CeilToInt(state.BurnRemaining);
                    return Choose($"Đang đốt Alien non · còn {seconds} giây", $"Incinerating baby alien · {seconds}s left");
                }
                string key = $"[{AlienHuntMission.InteractKey}] ";
                if (state.Fuel > 0 && state.AlienSlot > 0)
                    return key + Choose("Châm lửa đốt Alien", "Ignite the furnace");
                int held = m.LocalHeldIndex;
                if (held >= 0) return m.Actors[held].Kind == HuntKind.Jerrycan
                    ? state.Fuel == 0 ? key + Choose("Đổ nhiên liệu vào chảo", "Add fuel to the furnace") : Choose("Chảo đã có nhiên liệu", "The furnace already has fuel")
                    : m.Actors[held].Kind == HuntKind.Alien ? state.Fuel == 0
                        ? Choose("Đổ nhiên liệu trước khi đặt Alien non", "Add fuel before placing the baby alien") : state.AlienSlot == 0
                        ? key + Choose("Đặt Alien lên chảo", "Place the alien in the furnace") : Choose("Chảo đã có Alien", "The furnace already contains an alien")
                        : Choose("Cần can nhiên liệu hoặc Alien đã bắt", "Bring a fuel can or a captured alien");
                return state.Fuel == 0 ? Choose("Mang can nhiên liệu tới đây", "Bring a fuel can here")
                    : Choose("Mang Alien đã bắt tới đây", "Bring a captured alien here");
            }
        }
        public bool CanInteract(GameObject interactor) => interactor && AlienHuntMission.Instance
            && AlienHuntMission.Instance.Ready && !AlienHuntMission.Instance.Completed;
        public void Interact(GameObject interactor)
        { if (CanInteract(interactor)) AlienHuntMission.Instance.Request(-1, index, interactor); }
    }
}
