using System.Collections.Generic;
using EchoProtocol.Tools.Scanner;
using EchoProtocol.UI.HUD;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.UI;

namespace EchoProtocol.Salvage
{
    // Presentation only: the host placement manifest and existing scan results remain authoritative.
    public sealed class SalvageScannerMap : MaskableGraphic
    {
        private struct Room { public Bounds Bounds; }
        private struct Link { public Vector3 A,B; public float Width; }
        private readonly List<Room> _rooms=new();
        private readonly List<Link> _links=new();
        private readonly HashSet<int> _visited=new();
        private readonly List<HUDPurgeIcon> _icons = new();
        private int _visibleIcons;
        private NavMeshPath _homePath;
        private Vector3[] _homeCorners = System.Array.Empty<Vector3>();
        private float _nextHomePath;
        private bool _hasPose;
        private Vector3 _basePosition;
        private NetworkFieldScanner _scanner;
        private SalvageRunState _run;
        private int _revision=-1;
        private float _nextRefresh;
        private Vector3 _position;
        private Quaternion _rotation;
        private const float Radius=48;
        private static readonly Color Green=new(.28f,1,.12f,1);
        public static SalvageScannerMap Attach(RectTransform parent,NetworkFieldScanner scanner)
        {
            var existing=parent.Find("SalvageMapViewport");
            if(existing==null)
            {
                var viewport=new GameObject("SalvageMapViewport",typeof(RectTransform),typeof(RectMask2D));
                viewport.layer=parent.gameObject.layer;viewport.transform.SetParent(parent,false);Stretch((RectTransform)viewport.transform);
                var go=new GameObject("SeedMap",typeof(RectTransform),typeof(CanvasRenderer));go.layer=parent.gameObject.layer;go.transform.SetParent(viewport.transform,false);
                Stretch((RectTransform)go.transform);go.AddComponent<SalvageScannerMap>();
                existing=viewport.transform;
            }
            existing.gameObject.SetActive(true);
            var map=existing.GetComponentInChildren<SalvageScannerMap>(true);map._scanner=scanner;return map;
        }
        private static void Stretch(RectTransform rect)
        {rect.anchorMin=Vector2.zero;rect.anchorMax=Vector2.one;rect.offsetMin=rect.offsetMax=Vector2.zero;rect.pivot=Vector2.one*.5f;}
        protected override void Awake(){base.Awake();raycastTarget=false;}
        private void Update()
        {
            if(Time.unscaledTime<_nextRefresh)return;_nextRefresh=Time.unscaledTime+.1f;
            var run=SalvageRunState.Instance;
            if(run!=_run||run!=null&&run.MapRevision!=_revision)
            {_run=run;_revision=run!=null?run.MapRevision:-1;_visited.Clear();_nextHomePath=0;BuildManifest();}
            _hasPose=_scanner!=null&&_scanner.Object!=null&&_scanner.Object.IsValid&&_run!=null&&_run.Object!=null&&_run.Object.IsValid
                && _run.Site != null && _run.Site.ReturnPoint != null;
            if(!_hasPose){HideUnusedIcons(0);SetVerticesDirty();return;}
            _basePosition=_run.Site.ReturnPoint.position;
            _position=_scanner.transform.position;_rotation=Quaternion.Euler(0,-_scanner.transform.eulerAngles.y,0);
            RefreshIcons();
            if (Time.unscaledTime >= _nextHomePath)
            {
                _nextHomePath = Time.unscaledTime + .35f;
                _homeCorners = System.Array.Empty<Vector3>();
                if (_run.Phase == SalvagePhase.InDay && _run.LocalMapReady && !_run.Site.Contains(_position)
                    && NavMesh.SamplePosition(_position, out var from, 2f, NavMesh.AllAreas)
                    && NavMesh.SamplePosition(_basePosition, out var home, 3f, NavMesh.AllAreas)
                    && NavMesh.CalculatePath(from.position, home.position, NavMesh.AllAreas, _homePath ??= new NavMeshPath())
                    && _homePath.status == NavMeshPathStatus.PathComplete)
                    _homeCorners = _homePath.corners;
            }
            for(int i=0;i<_rooms.Count;i++)
            {var b=_rooms[i].Bounds;var point=_position;point.y=b.center.y;if(b.Contains(point))_visited.Add(i);}
            SetVerticesDirty();
        }
        private void RefreshIcons()
        {
            _visibleIcons = 0;
            if (_scanner.IsScanActive && _scanner.HasActiveResult)
            {
                if (_scanner.CurrentMode == FieldScannerMode.Motion && !_scanner.IsAlienHuntMode)
                {
                    foreach (var offset in _scanner.RadarOffsets)
                        PlaceIcon(_position + offset, PurgeIcon.Alien, 20, new Color(1f, .46f, .28f));
                }
                else
                {
                    foreach (var (position, definition) in _scanner.SalvageCargoHits)
                    {
                        var dimensions = _run.Site.ScrapSize(definition);
                        float span = Mathf.Max(dimensions.x, dimensions.y, dimensions.z);
                        float size = definition == SalvageLedger.CartDefinition ? 23 : span <= .65f ? 13 : span <= 1.65f ? 17 : 23;
                        PlaceIcon(position, PurgeIcon.Item, size, new Color(.2f, 1f, 1f));
                    }
                }
            }
            for (int seat = 0; seat < _run.Crew.Length; seat++)
            {
                var player = _run.Player(seat);
                if (player == null || player == _scanner.Object
                    || !player.TryGetComponent<EchoProtocol.Networking.LobbyPlayerState>(out var state) || state.Disconnected) continue;
                PlaceIcon(player.transform.position, PurgeIcon.Teammate, 18, new Color(.9f, .95f, .6f));
            }
            HideUnusedIcons(_visibleIcons);
        }

        private void PlaceIcon(Vector3 world, PurgeIcon kind, float size, Color tint)
        {
            Vector2 point = Project(world);
            if (!rectTransform.rect.Contains(point)) return;
            if (_visibleIcons == _icons.Count)
            {
                var root = new GameObject("Scanner map icon", typeof(RectTransform), typeof(CanvasRenderer), typeof(HUDPurgeIcon));
                root.layer = gameObject.layer;
                root.transform.SetParent(transform, false);
                var marker = root.GetComponent<HUDPurgeIcon>();
                marker.raycastTarget = false;
                marker.rectTransform.anchorMin = marker.rectTransform.anchorMax = new Vector2(.5f, .5f);
                _icons.Add(marker);
            }
            var icon = _icons[_visibleIcons++];
            icon.Kind = kind;
            icon.color = tint;
            float scale = Mathf.Clamp(Mathf.Min(rectTransform.rect.width, rectTransform.rect.height) / 180f, .7f, 1.5f);
            icon.rectTransform.sizeDelta = Vector2.one * (size * scale);
            icon.rectTransform.anchoredPosition = point;
            icon.gameObject.SetActive(true);
        }

        private void HideUnusedIcons(int first)
        {
            for (int i = first; i < _icons.Count; i++) _icons[i].gameObject.SetActive(false);
        }
        private void BuildManifest()
        {
            _rooms.Clear();_links.Clear();
            if(_run==null||_run.Object==null||!_run.Object.IsValid||_run.Site?.RandomMap==null)return;
            var map=_run.Site.RandomMap;int count=_run.MapPlacementCount;if(count<4||_run.MapVersion!=SalvageMapLayout.Version)return;
            var used=new HashSet<(int,int)>();
            for(int i=0;i<count;i++)
            {
                var p=_run.MapPlacements[i].Decode();var module=i==0?map.FixedBase:map.Rooms[p.Module];
                _rooms.Add(new Room {Bounds=SalvageMapLayout.WorldBounds(p,module.Footprint)});
                if(i==0)continue;
                var parent=_run.MapPlacements[p.Parent].Decode();var parentModule=p.Parent==0?map.FixedBase:map.Rooms[parent.Module];
                _links.Add(new Link {A=SalvageMapLayout.SocketPoint(parent,parentModule.Sockets[p.ParentSocket]),B=SalvageMapLayout.SocketPoint(p,module.Sockets[p.EntrySocket]),Width=map.Passage.Sockets[0].Width});
                used.Add((p.Parent,p.ParentSocket));used.Add((i,p.EntrySocket));
            }
            var manifest=new List<SalvageMapPlacement>();for(int i=0;i<count;i++)manifest.Add(_run.MapPlacements[i].Decode());
            var loop=SalvageMapLayout.LoopConnection(manifest,map.Rooms);
            _links.Add(new Link{A=SalvageMapLayout.SocketPoint(manifest[loop.From],map.Rooms[manifest[loop.From].Module].Sockets[loop.FromSocket]),B=SalvageMapLayout.SocketPoint(manifest[loop.To],map.Rooms[manifest[loop.To].Module].Sockets[loop.ToSocket]),Width=map.Passage.Sockets[0].Width});
            used.Add((loop.From,loop.FromSocket));used.Add((loop.To,loop.ToSocket));
            for(int i=0;i<count;i++)
            {
                var p=_run.MapPlacements[i].Decode();var module=i==0?map.FixedBase:map.Rooms[p.Module];
                for(int s=0;s<module.Sockets.Length;s++)if(!used.Contains((i,s)))
                {var a=SalvageMapLayout.SocketPoint(p,module.Sockets[s]);_links.Add(new Link {A=a,B=a+SalvageMapLayout.Direction(SalvageMapLayout.SocketDirection(p,module.Sockets[s]))*6,Width=map.Passage.Sockets[0].Width});}
            }
        }
        private Vector2 Project(Vector3 world)
        {var p=_rotation*(world-_position);float scale=Mathf.Min(rectTransform.rect.width,rectTransform.rect.height)/(Radius*2);return new Vector2(p.x,p.z)*scale;}
        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();var rect=rectTransform.rect;
            Quad(vh,new Vector2(rect.xMin,rect.yMin),new Vector2(rect.xMax,rect.yMin),new Vector2(rect.xMax,rect.yMax),new Vector2(rect.xMin,rect.yMax),new Color(.005f,.025f,.005f,.97f));
            if(!_hasPose)return;
            float scale=Mathf.Clamp(Mathf.Min(rect.width,rect.height)/180,.35f,1.5f);
            foreach(var link in _links)
            {
                var d=(link.B-link.A).normalized;var side=Vector3.Cross(Vector3.up,d)*link.Width*.5f;
                Quad(vh,Project(link.A-side),Project(link.A+side),Project(link.B+side),Project(link.B-side),new Color(.2f,.65f,.1f,.35f));
            }
            for(int i=0;i<_rooms.Count;i++)
            {
                var b=_rooms[i].Bounds;var a=Project(new Vector3(b.min.x,0,b.min.z));var c=Project(new Vector3(b.max.x,0,b.max.z));
                var bb=Project(new Vector3(b.max.x,0,b.min.z));var d=Project(new Vector3(b.min.x,0,b.max.z));
                bool seen=_visited.Contains(i);var ink=seen?Green:new Color(.3f,.55f,.12f,.45f);
                Quad(vh,a,bb,c,d,seen?new Color(.2f,.85f,.06f,.25f):new Color(.08f,.2f,.04f,.15f));
                Line(vh,a,bb,scale,ink);Line(vh,bb,c,scale,ink);Line(vh,c,d,scale,ink);Line(vh,d,a,scale,ink);
            }
            var routeColor = new Color(1, .77f, .25f, .95f);
            for (int i = 1; i < _homeCorners.Length; i++)
            {
                var start = Project(_homeCorners[i - 1]);
                var delta = Project(_homeCorners[i]) - start;
                var length = delta.magnitude;
                var direction = delta.normalized;
                for (float dash = 0; dash < length; dash += 7 * scale)
                    Line(vh, start + direction * dash, start + direction * Mathf.Min(dash + 4 * scale, length), 1.8f * scale, routeColor);
            }
            Dot(vh,Project(_basePosition),3*scale,new Color(1,.75f,.2f));
            for(float y=rect.yMin;y<rect.yMax;y+=5*scale)Line(vh,new Vector2(rect.xMin,y),new Vector2(rect.xMax,y),.4f*scale,new Color(0,0,0,.12f));
            Triangle(vh,new Vector2(0,5)*scale,new Vector2(-3,-3)*scale,new Vector2(3,-3)*scale,Color.white);
        }
        private static void Dot(VertexHelper vh,Vector2 p,float r,Color c)
        {Quad(vh,p+Vector2.up*r,p+Vector2.right*r,p+Vector2.down*r,p+Vector2.left*r,c);}
        private static void Line(VertexHelper vh,Vector2 a,Vector2 b,float width,Color c)
        {var d=(b-a).normalized;var s=new Vector2(-d.y,d.x)*width*.5f;Quad(vh,a-s,a+s,b+s,b-s,c);}
        private static void Quad(VertexHelper vh,Vector2 a,Vector2 b,Vector2 c,Vector2 d,Color color)
        {int n=vh.currentVertCount;vh.AddVert(a,color,Vector2.zero);vh.AddVert(b,color,Vector2.zero);vh.AddVert(c,color,Vector2.zero);vh.AddVert(d,color,Vector2.zero);vh.AddTriangle(n,n+1,n+2);vh.AddTriangle(n,n+2,n+3);}
        private static void Triangle(VertexHelper vh,Vector2 a,Vector2 b,Vector2 c,Color color)
        {int n=vh.currentVertCount;vh.AddVert(a,color,Vector2.zero);vh.AddVert(b,color,Vector2.zero);vh.AddVert(c,color,Vector2.zero);vh.AddTriangle(n,n+1,n+2);}
    }
}
