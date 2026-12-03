using EchoProtocol.Settings;
using EchoProtocol.Salvage;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;
using EchoProtocol.UI;
using EchoProtocol.UI.Result;

namespace EchoProtocol.Tests.EditMode.Controls
{
    public sealed class GameLanguageTests
    {
        private bool _hadPreference;
        private int _previousLanguage;
        [SetUp]
        public void SetUp()
        {
            _hadPreference = PlayerPrefs.HasKey("Echo.Language");
            _previousLanguage = PlayerPrefs.GetInt("Echo.Language");
            GameLanguage.Set(GameLocale.Vietnamese);
        }
        [TearDown]
        public void TearDown()
        {
            GameLanguage.Set((GameLocale)Mathf.Clamp(_previousLanguage, 0, 1));
            if (!_hadPreference) PlayerPrefs.DeleteKey("Echo.Language");
            else PlayerPrefs.SetInt("Echo.Language", _previousLanguage);
            PlayerPrefs.Save();
        }
        [Test]
        public void SelectionIsPersistedAndNotifiedOnce()
        {
            int changes = 0;
            System.Action callback = () => changes++;
            GameLanguage.Changed += callback;
            try
            {
                var previous = GameLanguage.Current;
                int persisted = PlayerPrefs.GetInt("Echo.Language");
                Assert.Throws<System.ArgumentOutOfRangeException>(() => GameLanguage.Set((GameLocale)2));
                Assert.That(GameLanguage.Current, Is.EqualTo(previous));
                Assert.That(PlayerPrefs.GetInt("Echo.Language"), Is.EqualTo(persisted));
                Assert.That(changes, Is.Zero);

                GameLanguage.Set(GameLocale.English);
                GameLanguage.Set(GameLocale.English);
                Assert.That(PlayerPrefs.GetInt("Echo.Language"), Is.EqualTo(1));
                Assert.That(changes, Is.EqualTo(1));
            }
            finally { GameLanguage.Changed -= callback; }
        }
        [Test]
        public void RoomCodeValidationUsesTheRequestedActionInBothLanguages()
        {
            var message = typeof(NetworkLobbyUI).GetMethod("RoomCodeRequired", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(message, Is.Not.Null);
            Assert.That(message.Invoke(null, new object[] { true }), Is.EqualTo("Nhập mã phòng bạn muốn tạo."));
            Assert.That(message.Invoke(null, new object[] { false }), Is.EqualTo("Nhập mã phòng do chủ phòng gửi."));
            GameLanguage.Set(GameLocale.English);
            Assert.That(message.Invoke(null, new object[] { true }), Is.EqualTo("Enter a code for your new room."));
            Assert.That(message.Invoke(null, new object[] { false }), Is.EqualTo("Enter the room code shared by the host."));
        }

        [Test]
        public void SalvageHudAndFeedbackFollowTheLocalLanguage()
        {
            var root = new GameObject("Salvage HUD test", typeof(RectTransform), typeof(Canvas));
            var hud = root.AddComponent<SalvageHUD>();
            const BindingFlags instanceMethod = BindingFlags.Instance | BindingFlags.NonPublic;
            try
            {
                typeof(SalvageHUD).GetMethod("Awake", instanceMethod).Invoke(hud, null);
                root.transform.Find("SalvageTerminal").gameObject.SetActive(true);
                typeof(SalvageHUD).GetMethod("Feedback", instanceMethod).Invoke(hud, new object[] { "Cả đội cần ở căn cứ để khởi hành." });
                var labels = root.GetComponentsInChildren<Text>(true);
                Assert.That(labels.Select(label => label.text), Does.Contain("NHIỆM VỤ THU HỒI"));
                Assert.That(labels.Select(label => label.text), Does.Contain("Cả đội cần ở căn cứ để khởi hành."));
                var vietnameseNames = SalvageLedger.Types.Select(item => item.DisplayName).ToArray();
                Assert.That(vietnameseNames, Does.Contain("Mô-đun liên lạc"));

                GameLanguage.Set(GameLocale.English);
                Assert.That(labels.Select(label => label.text), Does.Contain("SALVAGE OBJECTIVES"));
                Assert.That(labels.Select(label => label.text), Does.Contain("SELL / STORAGE"));
                Assert.That(labels.Select(label => label.text), Does.Contain("Everyone must be at base before departure."));
                var englishNames = SalvageLedger.Types.Select(item => item.DisplayName).ToArray();
                Assert.That(englishNames, Does.Contain("Communication Module"));
                Assert.That(vietnameseNames.Zip(englishNames, (vi, en) => vi != en).All(changed => changed), Is.True);

                GameLanguage.Set(GameLocale.Vietnamese);
                Assert.That(labels.Select(label => label.text), Does.Contain("NHIỆM VỤ THU HỒI"));
            }
            finally
            {
                typeof(SalvageHUD).GetMethod("OnDestroy", instanceMethod).Invoke(hud, null);
                Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void DynamicCountersTranslateInBothDirectionsWithoutChangingNumbers()
        {
            const string vietnamese = "Lắp lõi năng lượng vào trạm cấp điện    2/4";
            GameLanguage.Set(GameLocale.English);
            string english = GameLanguage.Translate(vietnamese);
            Assert.That(english, Is.EqualTo("Insert Energy Cores into the Sector Box    2/4"));
            GameLanguage.Set(GameLocale.Vietnamese);
            Assert.That(GameLanguage.Translate(english), Is.EqualTo(vietnamese));
        }
        [Test]
        public void RichTextAndMultilineStatusKeepTheirLayout()
        {
            GameLanguage.Set(GameLocale.English);
            Assert.That(GameLanguage.Translate("<b>Nhiệm vụ</b>\nCần cứu · 12s"),
                Is.EqualTo("<b>Objectives</b>\nNeeds revival · 12s"));
        }

        [TestCase("VÙNG NGẬP", "FLOODED GROUNDS")]
        [TestCase("THANH TRỪNG", "PURGE")]
        [TestCase("HẾT HẠN XÁC THỰC", "SECURITY HOLD EXPIRED")]
        [TestCase("Di chuyển: WASD hoặc phím mũi tên", "W/A/S/D or Arrow Keys to move")]
        [TestCase("Giữ E · 45% · 2/4 người\nCòn 00:10 · Đặt lại 00:30",
            "Hold E · 45% · 2/4 players\n00:10 remaining · Reset in 00:30")]
        public void MissionHudLabelsFollowTheSelectedLanguage(string vietnamese, string english)
        {
            GameLanguage.Set(GameLocale.English);
            Assert.That(GameLanguage.Translate(vietnamese), Is.EqualTo(english));
            GameLanguage.Set(GameLocale.Vietnamese);
            Assert.That(GameLanguage.Translate(english), Is.EqualTo(vietnamese));
        }

        [TestCase("02  DECODE", "02 Giải mã", "02 DECODE")]
        [TestCase("03  SYNC", "03 Đồng bộ", "03 SYNC")]
        [TestCase("SYNC SIGNAL  >", "ĐỒNG BỘ TÍN HIỆU  >", "SYNC SIGNAL  >")]
        [TestCase("EMERGENCY STOP", "DỪNG KHẨN CẤP", "EMERGENCY STOP")]
        [TestCase("THE SIGNAL IS STILL ALIVE", "TÍN HIỆU VẪN ĐANG HOẠT ĐỘNG", "THE SIGNAL IS STILL ALIVE")]
        [TestCase("MAIN POWER RESTORED", "ĐÃ KHÔI PHỤC NGUỒN ĐIỆN CHÍNH", "MAIN POWER RESTORED")]
        [TestCase("FACILITY GRID ONLINE", "LƯỚI ĐIỆN CƠ SỞ ĐÃ HOẠT ĐỘNG", "FACILITY GRID ONLINE")]
        [TestCase("SECURITY LOCKDOWN PROTOCOLS ENGAGED", "ĐÃ KÍCH HOẠT QUY TRÌNH PHONG TỎA AN NINH", "SECURITY LOCKDOWN PROTOCOLS ENGAGED")]
        public void RelaySerializedLabelsTranslateInBothDirections(
            string serialized, string vietnamese, string english)
        {
            Assert.That(GameLanguage.Translate(serialized), Is.EqualTo(vietnamese));
            GameLanguage.Set(GameLocale.English);
            Assert.That(GameLanguage.Translate(vietnamese), Is.EqualTo(english));
            GameLanguage.Set(GameLocale.Vietnamese);
            Assert.That(GameLanguage.Translate(english), Is.EqualTo(vietnamese));
        }

        [TestCase("ROOM_ABC123")]
        [TestCase("NeinMon")]
        [TestCase("01001000")]
        public void UnrecognizedDataIsPreserved(string value)
        {
            GameLanguage.Set(GameLocale.English);
            Assert.That(GameLanguage.Translate(value), Is.EqualTo(value));
        }
        [Test]
        public void ResultPlayerNameSurvivesLanguageChanges()
        {
            var root = new GameObject("ResultRoot", typeof(RectTransform), typeof(Canvas));
            var child = new GameObject("TeamName0", typeof(RectTransform), typeof(Text));
            child.transform.SetParent(root.transform);
            var status = new GameObject("StatusLabel", typeof(RectTransform), typeof(Text));
            status.transform.SetParent(root.transform);
            root.AddComponent<CinematicResultSceneController>();
            var localization = root.AddComponent<LocalizedCanvas>();
            var name = child.GetComponent<Text>();
            var statusText = status.GetComponent<Text>();
            name.text = "READY";
            statusText.text = "READY";
            var update = typeof(LocalizedCanvas).GetMethod("LateUpdate", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            try
            {
                update.Invoke(localization, null);
                Assert.That(name.text, Is.EqualTo("READY"));
                Assert.That(statusText.text, Is.EqualTo("SẴN SÀNG"));
                GameLanguage.Set(GameLocale.English);
                update.Invoke(localization, null);
                Assert.That(name.text, Is.EqualTo("READY"));
                Assert.That(statusText.text, Is.EqualTo("READY"));
                GameLanguage.Set(GameLocale.Vietnamese);
                update.Invoke(localization, null);
                Assert.That(name.text, Is.EqualTo("READY"));
            }
            finally { Object.DestroyImmediate(root); }
        }
    }
}
