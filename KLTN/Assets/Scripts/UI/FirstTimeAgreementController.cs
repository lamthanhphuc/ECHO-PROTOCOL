using System;
using System.Security.Cryptography;
using System.Text;
using EchoProtocol.Api;
using EchoProtocol.Auth;
using EchoProtocol.Core;
using EchoProtocol.Settings;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace EchoProtocol.UI
{
    [Serializable] public sealed class PolicyDocument { public string id, version, titleVi, titleEn, bodyVi, bodyEn; }
    [Serializable] public sealed class PolicyBundle { public string bundleVersion, effectiveDate, operatorName, supportEmail; public PolicyDocument[] documents; }
    [Serializable] public sealed class PolicyStatus { public bool accepted; public string bundleVersion, contentSha256; }
    [Serializable] public sealed class PolicyStatusResponse { public bool success; public PolicyStatus data; }
    [Serializable] public sealed class PolicyDocumentsData { public PolicyBundle bundle; public string contentSha256; }
    [Serializable] public sealed class PolicyDocumentsResponse { public bool success; public PolicyDocumentsData data; }
    [Serializable] public sealed class PolicyAcceptance
    {
        public string bundleVersion, contentSha256, locale;
        public bool adultConfirmed, warningAcknowledged, termsAccepted, privacyNoticeAcknowledged, communityAccepted, transactionsAccepted;
    }

    // One persistent modal, with a public offline reader and an authenticated server gate.
    public sealed class FirstTimeAgreementController : MonoBehaviour
    {
        private static FirstTimeAgreementController _instance;
        internal static bool IsVisible => _instance != null && _instance._overlay != null && _instance._overlay.activeInHierarchy;
        private GameObject _overlay, _reader;
        private RectTransform _window;
        private Text _heading, _warning, _warningHeading, _documentHeading, _agreementLabel, _status, _readText, _readTitle;
        private Text _acceptLabel, _declineLabel, _languageLabel, _readCloseLabel;
        private Button _accept;
        private Toggle _agreement;
        private Button[] _documents;
        private PolicyBundle _bundle;
        private string _hash, _owner, _destination, _acceptedOwner;
        private bool _required, _busy, _serverKnown, _failed;
        private int _generation, _reading = -1;
        private readonly PlayerInteractionControlLock _lock = new();
        private string L(string vi, string en) => GameLanguage.Choose(vi, en);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => _instance = null;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Register()
        {
            SceneManager.sceneLoaded -= SceneLoaded;
            SceneManager.sceneLoaded += SceneLoaded;
            SceneLoaded(SceneManager.GetActiveScene(), LoadSceneMode.Single);
        }
        private static void SceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (scene.name == GameConstants.SceneLogin) Ensure();
            if (scene.name != GameConstants.SceneMainMenu && scene.name != GameConstants.SceneLobby
                && !EchoProtocol.Networking.LobbyMapCatalog.IsGameplayScene(scene.name)) return;
            if (AuthSession.IsAuthenticated && (_instance == null || _instance._acceptedOwner != AuthSession.CurrentUserId))
                Require(null);
        }
        public static void Require(string destination)
        {
            var screen = Ensure();
            screen._required = true;
            screen._destination = destination;
            screen._owner = AuthSession.CurrentUserId;
            screen._agreement.isOn = false;
            screen._overlay.SetActive(false);
            screen._reader.SetActive(false);
            screen._lock.Acquire(screen.gameObject, allowWhileDowned: true);
            screen.Check();
        }
        public static void OpenPolicies()
        {
            var screen = Ensure();
            if (screen._required && screen._overlay.activeSelf) return;
            screen._required = false;
            screen._overlay.SetActive(true);
            screen._reader.SetActive(false);
            screen._lock.Acquire(screen.gameObject, allowWhileDowned: true);
            screen.Render();
        }
        public static void ClearSession()
        {
            if (_instance == null) return;
            _instance._generation++;
            _instance._acceptedOwner = null;
            _instance._required = false;
            _instance._busy = false;
            _instance.Close();
        }
        private static FirstTimeAgreementController Ensure()
        {
            if (_instance == null) new GameObject("Policies", typeof(RectTransform)).AddComponent<FirstTimeAgreementController>();
            return _instance;
        }
        private void Awake()
        {
            _instance = this;
            DontDestroyOnLoad(gameObject);
            var resource = Resources.Load<TextAsset>("Legal/policies");
            _bundle = JsonUtility.FromJson<PolicyBundle>(resource.text);
            using (var sha = SHA256.Create()) _hash = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(resource.text.TrimStart('\uFEFF').Replace("\r\n", "\n")))).Replace("-", "").ToLowerInvariant();
            Build();
            _overlay.SetActive(false);
            GameLanguage.Changed += Render;
        }
        private void OnDestroy() { GameLanguage.Changed -= Render; _lock.Release(); if (_instance == this) _instance = null; }
        private void Update()
        {
            if (!_overlay.activeSelf) return;
            if (_required && (!AuthSession.IsAuthenticated || AuthSession.CurrentUserId != _owner)) { ClearSession(); return; }
            if (EventSystem.current == null)
                new GameObject("PolicyEventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule))
                    .GetComponent<InputSystemUIInputModule>().AssignDefaultActions();
            var bounds = ((RectTransform)transform).rect;
            _window.localScale = Vector3.one * Mathf.Max(.1f, Mathf.Min(1, (bounds.width - 32) / 1040, (bounds.height - 32) / 720));
            if (_lock.ConsumeEscape())
            {
                if (_reader.activeSelf) { _reader.SetActive(false); _reading = -1; }
                else if (!_required) Close();
            }
            _accept.interactable = _required && !_busy && (_failed || _serverKnown) && _agreement.isOn;
        }
        private void Check()
        {
            if (_busy) return;
            _busy = true; _failed = false; _serverKnown = false;
            int generation = ++_generation;
            Render();
            AuthRuntime.EnsureExists().Client.GetJson<PolicyStatusResponse>("/api/agreements/status", true, result =>
            {
                if (!Current(generation)) return;
                if (!result.IsSuccess || result.Data?.success != true || result.Data.data == null) { Failure(); return; }
                var state = result.Data.data;
                if (state.accepted) { _busy = false; Finish(); return; }
                if (state.bundleVersion == _bundle.bundleVersion && state.contentSha256 == _hash)
                { _busy = false; _serverKnown = true; ShowRequired(); Render(); return; }
                AuthRuntime.EnsureExists().Client.GetJson<PolicyDocumentsResponse>("/api/agreements/documents", false, documents =>
                {
                    if (!Current(generation)) return;
                    var data = documents.Data?.data;
                    if (!documents.IsSuccess || documents.Data?.success != true || data?.bundle?.documents == null
                        || data.bundle.documents.Length != 4 || string.IsNullOrEmpty(data.contentSha256)) { Failure(); return; }
                    _bundle = data.bundle; _hash = data.contentSha256;
                    _agreement.isOn = false;
                    _reader.SetActive(false); _reading = -1;
                    _busy = false; _serverKnown = true; ShowRequired(); Render();
                });
            });
        }
        private bool Current(int generation) => this != null && generation == _generation
            && AuthSession.IsAuthenticated && AuthSession.CurrentUserId == _owner && _required;
        private void ShowRequired()
        {
            GameUIFeedback.Instance.EndStartupForAgreement();
            _overlay.SetActive(true);
        }
        private void Failure() { _busy = false; _failed = true; _serverKnown = false; ShowRequired(); Render(); }
        private void Accept()
        {
            if (_busy || !_accept.interactable) return;
            if (!_serverKnown) { Check(); return; }
            _busy = true; _failed = false; Render();
            int generation = ++_generation;
            AuthRuntime.EnsureExists().Client.PostJson<PolicyAcceptance, PolicyStatusResponse>("/api/agreements/accept",
                new PolicyAcceptance { bundleVersion = _bundle.bundleVersion, contentSha256 = _hash,
                    locale = GameLanguage.Current == GameLocale.Vietnamese ? "vi" : "en", adultConfirmed = true,
                    warningAcknowledged = true, termsAccepted = true, privacyNoticeAcknowledged = true,
                    communityAccepted = true, transactionsAccepted = true }, true, result =>
                {
                    if (!Current(generation)) return;
                    _busy = false;
                    if (result.IsSuccess && result.Data?.success == true && result.Data.data?.accepted == true) Finish();
                    else { _agreement.isOn = false; Failure(); }
                });
        }
        private void Finish()
        {
            _acceptedOwner = _owner;
            string destination = _destination;
            _required = false; Close();
            if (!string.IsNullOrEmpty(destination)) GameUIFeedback.LoadScene(destination);
        }
        private void Close() { _overlay.SetActive(false); _lock.Release(); _reading = -1; }
        private void Decline()
        {
            if (!_required) { Close(); return; }
            AuthRuntime.EnsureExists().AuthService.LogoutLocal();
            GameUIFeedback.LoadScene(GameConstants.SceneLogin);
        }
        private void Read(int index)
        {
            _reading = index;
            _reader.SetActive(true); _reader.transform.SetAsLastSibling();
            Render();
            Canvas.ForceUpdateCanvases();
            _reader.GetComponentInChildren<ScrollRect>().verticalNormalizedPosition = 1;
        }
        private void Render()
        {
            if (_heading == null) return;
            _heading.text = _required ? L("TRƯỚC KHI BẮT ĐẦU", "BEFORE YOU BEGIN") : L("THÔNG TIN & CHÍNH SÁCH", "INFORMATION & POLICIES");
            _warning.text = L("Trò chơi dành cho người từ 18 tuổi, có nội dung kinh dị, tình huống bất ngờ, âm thanh lớn, ánh sáng nhấp nháy và bạo lực giả tưởng. Hãy điều chỉnh âm lượng và dừng chơi nếu cảm thấy không thoải mái.",
                "For adults 18 and over. Contains horror themes, sudden scares, loud audio, flashing effects and fantasy violence. Adjust volume and stop playing if uncomfortable.");
            _agreement.gameObject.SetActive(_required); _accept.gameObject.SetActive(_required);
            _warningHeading.text = L("CẢNH BÁO NỘI DUNG", "CONTENT WARNING");
            _documentHeading.text = L("Tài liệu cần đọc trước khi tiếp tục", "Documents to review before continuing");
            _agreementLabel.text = L("Tôi xác nhận đã đủ 18 tuổi, đã xem cảnh báo nội dung, đồng ý Điều khoản sử dụng, Quy tắc cộng đồng và Chính sách giao dịch, đồng thời xác nhận đã được cung cấp Chính sách quyền riêng tư.",
                "I confirm I am at least 18, acknowledge the content warning, accept the Terms, Community Rules and Transaction Policy, and acknowledge receipt of the Privacy Notice.");
            _acceptLabel.text = _failed ? L("TIẾP TỤC", "CONTINUE") : L("ĐỒNG Ý & TIẾP TỤC", "AGREE & CONTINUE");
            _declineLabel.text = _required ? L("ĐĂNG XUẤT", "SIGN OUT") : L("QUAY LẠI", "BACK");
            _languageLabel.text = GameLanguage.Current == GameLocale.Vietnamese ? "VI" : "EN";
            _readCloseLabel.text = L("QUAY LẠI", "BACK");

            _status.text = _busy ? L("Đang kiểm tra/lưu xác nhận...", "Checking/saving acceptance...")
                : _failed ? L("Không thể kết nối. Kiểm tra mạng rồi chọn Tiếp tục.", "Unable to connect. Check your connection and select Continue.")
                : L("Cập nhật: ", "Updated: ") + DisplayDate(_bundle.effectiveDate) + " · hoangdhse184661@fpt.edu.vn";
            _status.color = _failed ? new Color(.9f,.48f,.46f) : new Color(.72f,.74f,.73f);
            for (int i = 0; i < _documents.Length; i++)
                _documents[i].GetComponentInChildren<Text>().text =
                    (GameLanguage.Current == GameLocale.Vietnamese ? _bundle.documents[i].titleVi : _bundle.documents[i].titleEn).ToUpperInvariant();
            if (_reading >= 0)
            {
                var doc = _bundle.documents[_reading];
                _readTitle.text = (GameLanguage.Current == GameLocale.Vietnamese ? doc.titleVi : doc.titleEn);
                _readText.text = GameLanguage.Current == GameLocale.Vietnamese ? doc.bodyVi : doc.bodyEn;
            }
        }
        private static string DisplayDate(string date)
        {
            return DateTime.TryParseExact(date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var parsed) ? parsed.ToString("dd/MM/yyyy") : "";
        }
        private void Build()
        {
            var canvas = gameObject.AddComponent<Canvas>(); canvas.renderMode = RenderMode.ScreenSpaceOverlay; canvas.sortingOrder = 31000;
            var scaler = gameObject.AddComponent<CanvasScaler>(); scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1600,900); scaler.matchWidthOrHeight = .5f;
            gameObject.AddComponent<GraphicRaycaster>();
            _overlay = Rect("AgreementOverlay", transform).gameObject;
            Stretch((RectTransform)_overlay.transform);
            _overlay.AddComponent<Image>().color = new Color(.02f, .035f, .05f, .38f);
            _window = Rect("Window",_overlay.transform); _window.anchorMin = _window.anchorMax = _window.pivot = new Vector2(.5f,.5f); _window.sizeDelta = new Vector2(1040,720);
            _window.gameObject.AddComponent<Image>().color = new Color32(29, 40, 47, 250);
            AddBorder(_window.gameObject, new Color32(113, 126, 129, 255));
            Fill(_window, "TopAccent", 0, 0, 1040, 3, IndustrialUiStyle.Accent);
            Fill(_window, "HeaderRule", 36, 87, 968, 1, new Color32(100, 111, 115, 255));
            _heading = Label(_window,"Heading",36,22,650,48,30);
            _heading.color = IndustrialUiStyle.Accent;
            Button(_window,"Language",884,23,120,48,()=> { GameLanguage.Set(GameLanguage.Current==GameLocale.Vietnamese?GameLocale.English:GameLocale.Vietnamese); },out _languageLabel);

            Fill(_window, "WarningSurface", 36, 108, 968, 154, new Color32(57, 40, 43, 255));
            Fill(_window, "WarningAccent", 36, 108, 3, 154, new Color32(197, 101, 96, 255));
            var warningIcon = Rect("WarningIcon", _window);
            Position(warningIcon, 54, 124, 34, 34);
            var warningInk = new Color32(241, 169, 158, 255);
            warningIcon.gameObject.AddComponent<SettingsIconGraphic>().Configure(SettingsIcon.Age18, warningInk);
            _warningHeading = Label(_window,"WarningHeading",100,124,878,34,20);
            _warningHeading.color = warningInk;
            _warning = Label(_window,"ContentWarning",54,166,926,76,20);
            _warning.alignment = TextAnchor.UpperLeft;
            _documentHeading = Label(_window, "DocumentHeading", 36, 280, 968, 32, 20);
            _documents = new Button[4];
            for (int i=0;i<4;i++) { int index=i; _documents[i]=Button(_window,"Document"+i,36+(i%2)*490,322+(i/2)*58,478,48,()=>Read(index),out _); }
            _agreement = Checkbox("Agreement",458,102,out _agreementLabel);
            _status=Label(_window,"PolicyStatus",36,570,968,36,17);
            Fill(_window, "FooterRule", 36, 621, 968, 1, new Color32(100, 111, 115, 255));

            var decline = Button(_window,"Decline",36,648,260,48,Decline,out _declineLabel);
            ActionColors(decline, false);
            _accept=Button(_window,"Accept",610,648,394,48,Accept,out _acceptLabel);
            ActionColors(_accept, true);
            _reader=Rect("DocumentReader",_window).gameObject; Stretch((RectTransform)_reader.transform);
            _reader.AddComponent<Image>().color = new Color32(29, 40, 47, 255);
            AddBorder(_reader, new Color32(113, 126, 129, 255));
            _readTitle=Label(_reader.transform,"DocumentTitle",30,22,980,50,23);
            var viewport=Rect("Viewport",_reader.transform); Position(viewport,30,90,980,530);
            viewport.gameObject.AddComponent<Image>().color = new Color32(22, 31, 37, 255); viewport.gameObject.AddComponent<Mask>().showMaskGraphic=false;
            var content=Rect("Content",viewport); content.anchorMin=new Vector2(0,1); content.anchorMax=Vector2.one; content.pivot=new Vector2(.5f,1); content.sizeDelta=Vector2.zero;
            _readText=content.gameObject.AddComponent<Text>(); Style(_readText,20); _readText.alignment=TextAnchor.UpperLeft;
            var fitter=content.gameObject.AddComponent<ContentSizeFitter>(); fitter.verticalFit=ContentSizeFitter.FitMode.PreferredSize;
            var scroll=_reader.AddComponent<ScrollRect>(); scroll.viewport=viewport; scroll.content=content; scroll.horizontal=false; scroll.movementType=ScrollRect.MovementType.Clamped;
            Button(_reader.transform,"Back",744,648,266,48,()=>{_reader.SetActive(false);_reading=-1;},out _readCloseLabel);
            _reader.SetActive(false);
        }
        private static void ActionColors(Button button, bool primary)
        {
            button.image.color = primary ? new Color32(134, 49, 49, 255) : new Color32(45, 58, 65, 255);
            AddBorder(button.gameObject, primary ? new Color32(219, 144, 128, 255) : new Color32(106, 120, 123, 255));
            var colors = button.colors;
            colors.highlightedColor = colors.selectedColor = new Color(1.28f, 1.21f, 1.15f);
            colors.pressedColor = new Color(.78f, .76f, .74f);
            colors.disabledColor = new Color(.52f, .54f, .56f, .92f);
            button.colors = colors;
        }
        private Toggle Checkbox(string name,float y,float height,out Text label)
        {
            var rect=Rect(name,_window); Position(rect,36,y,968,height);
            var hitArea=rect.gameObject.AddComponent<Image>(); hitArea.color=new Color32(38, 50, 57, 255);
            AddBorder(rect.gameObject, new Color32(84, 99, 103, 255));
            var toggle=rect.gameObject.AddComponent<Toggle>();
            var box=Rect("Box",rect); Position(box,15,15,28,28); var background=box.gameObject.AddComponent<Image>(); background.color=new Color32(70, 84, 91, 255);
            AddBorder(box.gameObject, IndustrialUiStyle.Accent);
            var check=Rect("Check",box); Stretch(check); check.offsetMin=new Vector2(5,5);check.offsetMax=new Vector2(-5,-5);
            var mark=check.gameObject.AddComponent<Image>();mark.color=IndustrialUiStyle.Accent; toggle.targetGraphic=background;toggle.graphic=mark;toggle.isOn=false;
            label=Label(rect,"Caption",59,12,883,height-24,18); label.alignment=TextAnchor.UpperLeft;
            return toggle;
        }
        private static RectTransform Rect(string name,Transform parent) { var r=new GameObject(name,typeof(RectTransform)).GetComponent<RectTransform>();r.SetParent(parent,false);return r; }
        private static void Stretch(RectTransform r) { r.anchorMin=Vector2.zero;r.anchorMax=Vector2.one;r.offsetMin=r.offsetMax=Vector2.zero; }
        private static void Position(RectTransform r,float x,float y,float w,float h) { r.anchorMin=r.anchorMax=r.pivot=new Vector2(0,1);r.anchoredPosition=new Vector2(x,-y);r.sizeDelta=new Vector2(w,h); }
        private static void Style(Text t,int size) { t.font=UiTypographyTheme.BodyLegacy;t.fontSize=size;t.color=IndustrialUiStyle.Text;t.raycastTarget=false;t.supportRichText=false; }
        private static Text Label(Transform parent,string name,float x,float y,float w,float h,int size) { var r=Rect(name,parent);Position(r,x,y,w,h);var t=r.gameObject.AddComponent<Text>();Style(t,size);t.alignment=TextAnchor.MiddleLeft;return t; }
        private static void Fill(Transform parent,string name,float x,float y,float w,float h,Color color)
        {
            var rect = Rect(name, parent);
            Position(rect, x, y, w, h);
            var image = rect.gameObject.AddComponent<Image>();
            image.color = color;
            image.raycastTarget = false;
        }
        private static void AddBorder(GameObject owner, Color color)
        {
            var outline = owner.GetComponent<Outline>() ?? owner.AddComponent<Outline>();
            outline.effectColor = color;
            outline.effectDistance = new Vector2(1, -1);
        }
        private static Button Button(Transform parent,string name,float x,float y,float w,float h,UnityEngine.Events.UnityAction action,out Text label)
        {
            var r=Rect(name,parent);Position(r,x,y,w,h);var image=r.gameObject.AddComponent<Image>();image.color=new Color(.11f,.075f,.075f);
            var button=r.gameObject.AddComponent<Button>();button.targetGraphic=image;button.onClick.AddListener(action);
            label=Label(r,"Label",12,0,w-24,h,18);label.font=UiTypographyTheme.ButtonLegacy;label.alignment=TextAnchor.MiddleCenter;
            ActionColors(button, false);
            EchoProtocol.Audio.GameAudioRuntime.RegisterButton(button);
            return button;
        }
    }
}
