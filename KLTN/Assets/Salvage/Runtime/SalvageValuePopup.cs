using System.Globalization;
using TMPro;
using UnityEngine;

namespace EchoProtocol.Salvage
{
    // Temporary world-space price; never a permanent HUD marker.
    [DefaultExecutionOrder(310)]
    public sealed class SalvageValuePopup : MonoBehaviour
    {
        private Transform _follow;
        private SalvageScrap _scrap;
        private Vector3 _offset;
        private TextMeshPro _text,_lossText;
        private float _expires,_refreshed=-100;
        private int _loss;
        private SalvageRunState _run;
        private readonly RaycastHit[] _occlusion = new RaycastHit[12];
        public int CargoSerial { get; private set; }
        public static SalvageValuePopup Show(Vector3 point,int value,int loss=0,Transform follow=null,int serial=0)
        {
            // A reliable loss RPC may arrive after the cargo despawn. Reuse its surviving receipt.
            if(serial>0)foreach(var existing in FindObjectsByType<SalvageValuePopup>())
                if(existing.CargoSerial==serial&&existing._run==SalvageRunState.Instance)
                {existing.Refresh(value,loss);return existing;}
            var go=new GameObject("Salvage temporary cargo value");var popup=go.AddComponent<SalvageValuePopup>();
            popup.CargoSerial=serial;popup._run=SalvageRunState.Instance;
            popup._text=popup.Text("Current price",go.transform,2.8f);
            popup._lossText=popup.Text("Confirmed loss",go.transform,2.45f);
            popup._lossText.transform.localPosition=new Vector3(0,-.16f,-.008f);
            popup._text.transform.localPosition=new Vector3(0,.015f,-.012f);
            go.transform.position=point;popup._follow=follow;popup._scrap=follow!=null?follow.GetComponent<SalvageScrap>():null;
            popup._offset=follow!=null?point-follow.position:Vector3.zero;popup.Refresh(value,loss);return popup;
        }
        private TextMeshPro Text(string label,Transform parent,float size)
        {
            var go=new GameObject(label);go.transform.SetParent(parent,false);var text=go.AddComponent<TextMeshPro>();
            text.font=Resources.Load<TMP_FontAsset>("UI/MainMenuTypography/OswaldTMP")??TMP_Settings.defaultFontAsset;
            var overlay = Resources.Load<Material>("Salvage/Fx/SalvagePriceText");
            if (overlay != null) text.fontSharedMaterial = overlay;
            text.fontSize=size;text.alignment=TextAlignmentOptions.Center;text.fontStyle=FontStyles.Bold;
            text.rectTransform.sizeDelta=new Vector2(.85f,.27f);text.textWrappingMode=TextWrappingModes.NoWrap;
            text.enableAutoSizing=true;text.fontSizeMin=1.55f;text.fontSizeMax=size;
            text.raycastTarget=false;text.outlineWidth=.1f;text.outlineColor=new Color32(7,15,12,255);
            return text;
        }
        public void Refresh(int value,int loss)
        {
            value=Mathf.Max(0,value);loss=Mathf.Max(0,loss);
            _loss=Time.unscaledTime-_refreshed<.4f?_loss+loss:loss;
            _text.text="$ "+value.ToString("N0",CultureInfo.InvariantCulture);
            _text.color=new Color(.3f,1,.36f);
            _lossText.text=_loss>0?"−$ "+_loss.ToString("N0",CultureInfo.InvariantCulture):"";
            _lossText.color=new Color(1,.19f,.19f);_refreshed=Time.unscaledTime;_expires=_refreshed+3;
            if(value==0){_scrap=null;_follow=null;}
        }
        private void LateUpdate()
        {
            float remaining=_expires-Time.unscaledTime;if(remaining<=0){Destroy(gameObject);return;}
            var camera=SalvagePresentation.ViewCamera;if(camera==null)return;
            if(_scrap!=null)
            {
                if(_scrap.TryPresentationCargo(out var cargo)&&cargo.State==SalvageCargoState.Held){Destroy(gameObject);return;}
                var bounds = _scrap.WorldBounds;
                transform.position = bounds.center + camera.transform.up * Mathf.Clamp(bounds.extents.y * .65f, .15f, .6f);
            }
            else if(_follow!=null)transform.position=_follow.position+_offset;
            transform.rotation=camera.transform.rotation;
            float distance=Vector3.Distance(transform.position,camera.transform.position);
            float scale=Mathf.Clamp(distance*.43f,.7f,5),age=Time.unscaledTime-_refreshed;
            float pop=PlayerCameraSettings.ReduceMotion?1:1+Mathf.Sin(Mathf.Clamp01(age/.22f)*Mathf.PI)*.12f;
            transform.localScale=Vector3.one*scale*pop;
            float fade=Mathf.Clamp01(remaining/.45f)*Mathf.Clamp01(age/.08f);
            bool visible=distance<15&&camera.WorldToViewportPoint(transform.position).z>.1f&&!PlayerInteractionControlLock.HasModal;
            if (visible)
            {
                var direction = (transform.position - camera.transform.position) / distance;
                int count = Physics.RaycastNonAlloc(camera.transform.position, direction, _occlusion, Mathf.Max(0, distance - .12f),
                    ~0, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < count; i++)
                    if (_occlusion[i].collider.GetComponentInParent<SalvageScrap>() == null
                        && _occlusion[i].collider.GetComponentInParent<EchoProtocol.Networking.LobbyPlayerState>() == null)
                    { visible = false; break; }
            }
            _text.enabled=visible;_lossText.enabled=visible;
            _text.alpha=fade;_lossText.alpha=fade;
        }
    }
}
