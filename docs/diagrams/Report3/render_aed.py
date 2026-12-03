from pathlib import Path
from xml.etree import ElementTree as E
import math
import sys
from PIL import Image, ImageDraw, ImageFont

source = E.parse(Path(__file__).with_name('R3_StateMachine_19_AED_Effect.drawio'))
dest = Path(sys.argv[1])
dest.mkdir(parents=True, exist_ok=True)

def attributes(c):
    return {k:v for x in c.get('style','').split(';') if x for k,_,v in [x.partition('=')]}
def box(cell):
    geo=cell.find('mxGeometry')
    x,y,w,h=(float(geo.get(k,'0')) for k in ['x','y','width','height'])
    return x,y,w,h
def pos(cell,style,side,default):
    x,y,w,h=box(cell)
    return (x+w*float(style.get(side+'X',default[0])),y+h*float(style.get(side+'Y',default[1])))
def font(sz,bold):
    f=Path('C:/Windows/Fonts')/('arialbd.ttf' if bold else 'arial.ttf')
    return ImageFont.truetype(str(f),max(1,round(sz*2)))
def render(d):
    cells={c.get('id'):c for c in d.iter('mxCell')}
    vertices=[c for c in cells.values() if c.get('vertex')=='1']
    edges=[c for c in cells.values() if c.get('edge')=='1']
    w=math.ceil(max(x+u for x,y,u,v in map(box,vertices)))+12
    h=math.ceil(max(y+v for x,y,u,v in map(box,vertices)))+12
    raster=Image.new('RGB',(w*2,h*2),'white')
    dr=ImageDraw.Draw(raster)
    svg=E.Element('svg',xmlns='http://www.w3.org/2000/svg',width=str(w),height=str(h),viewBox=f'0 0 {w} {h}')
    def el(tag,**atts):
        return E.SubElement(svg,tag,{k.replace('_','-'):str(v) for k,v in atts.items()})
    def sp(xy):return tuple(round(v*2) for v in xy)
    def line(points,color='#222222',width=2,arrow=False):
        el('polyline',points=' '.join(f'{x},{y}' for x,y in points),fill='none',stroke=color,stroke_width=width,stroke_linejoin='round')
        dr.line([sp(p) for p in points],fill=color,width=max(1,round(width*2)),joint='curve')
        if arrow:
            x,y=points[-1]; u,v=points[-2]
            angle=math.atan2(y-v,x-u)
            line([(x-9*math.cos(angle+.5),y-9*math.sin(angle+.5)),(x,y),(x-9*math.cos(angle-.5),y-9*math.sin(angle-.5))],color,width)
    def rect(x,y,a,b,fill,stroke=None,rad=0,sw=2):
        el('rect',x=x,y=y,width=a,height=b,rx=rad,fill=fill or 'none',stroke=stroke or 'none',stroke_width=sw)
        dr.rounded_rectangle(sp((x,y,x+a,y+b)),radius=rad*2,fill=fill,outline=stroke,width=max(1,round(sw*2)))
    def label(value,xy,style,bg=False,limits=None):
        if not value: return
        size=float(style.get('fontSize','18')); bold=int(style.get('fontStyle','0'))&1
        ft=font(size,bold); gap=size*1.19
        split=value.splitlines()
        x,y=xy
        if limits:
            if max(ft.getlength(l) for l in split)/2>limits-5:
                size*=min(.99,(limits-8)/(max(ft.getlength(l) for l in split)/2))
                ft=font(size,bold);gap=size*1.19
        if bg:
            mw=max(ft.getlength(l) for l in split)/2+10
            rect(x-mw/2,y-gap*len(split)/2,mw,gap*len(split),'white')
        color=style.get('fontColor','#111111')
        for i,l in enumerate(split):
            yy=y+(i-(len(split)-1)/2)*gap
            el('text',x=x,y=yy,fill=color,font_size=size,font_family='Arial, sans-serif',font_weight='bold' if bold else 'normal',text_anchor='middle',dominant_baseline='central').text=l
            dr.text(sp((x,yy)),l,fill=color,font=ft,anchor='mm')
    rect(0,0,w,h,'white')
    for c in edges:
        st=attributes(c); g=c.find('mxGeometry')
        points=[pos(cells[c.get('source')],st,'exit',(.5,1))]
        points.extend((float(q.get('x','0')),float(q.get('y','0'))) for q in g.findall('./Array/mxPoint'))
        points.append(pos(cells[c.get('target')],st,'entry',(.5,0)))
        line(points,width=float(st.get('strokeWidth','2')),arrow=True)
        if c.get('value'):
            x,y=points[0]; x2,y2=points[-1]
            qp=g.find('mxPoint')
            if qp is not None:
                x+=float(qp.get('x',0));y+=float(qp.get('y',0))
                x2+=float(qp.get('x',0));y2+=float(qp.get('y',0))
            label(c.get('value'),((x+x2)/2,(y+y2)/2),st,True)
    for c in vertices:
        st=attributes(c); x,y,a,b=box(c)
        parent=cells.get(c.get('parent'))
        if parent is not None and parent.get('vertex')=='1':
            px,py,pw,ph=box(parent)
            geo=c.find('mxGeometry')
            if geo.get('relative')=='1':
                x=x*pw
                y=y*ph
            x,y=x+px,y+py
        fill=st.get('fillColor','#ffffff'); stroke=st.get('strokeColor','#222222')
        fill=None if fill=='none' else fill
        stroke=None if stroke=='none' else stroke
        width=float(st.get('strokeWidth','2'))
        if 'ellipse' in st:
            el('ellipse',cx=x+a/2,cy=y+b/2,rx=a/2,ry=b/2,fill=fill or 'none',stroke=stroke or 'none',stroke_width=width)
            dr.ellipse(sp((x,y,x+a,y+b)),fill=fill,outline=stroke,width=max(1,round(width*2)))
        elif 'rhombus' in st:
            points=[(x+a/2,y),(x+a,y+b/2),(x+a/2,y+b),(x,y+b/2)]
            el('polygon',points=' '.join(f'{u},{v}' for u,v in points),fill=fill or 'none',stroke=stroke or 'none',stroke_width=width)
            dr.polygon([sp(q) for q in points],fill=fill)
            line(points+[points[0]],stroke or '#222222',width)
        elif 'text' not in st:
            rect(x,y,a,b,fill,stroke,12 if st.get('rounded')=='1' else 0,width)
        label(c.get('value'),(x+a/2,y+b/2),st,c.get('id','').startswith('label_') and c.get('id')!='label_e0',a)
    E.ElementTree(svg).write(dest/(d.get('id')+'.svg'),encoding='utf-8',xml_declaration=True)
    raster.save(dest/(d.get('id')+'.png'),optimize=True)
for diagram in source.getroot():
    render(diagram)
