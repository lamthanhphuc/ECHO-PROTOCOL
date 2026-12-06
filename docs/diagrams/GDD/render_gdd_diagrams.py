from pathlib import Path
from math import hypot
from reportlab.pdfgen import canvas
from reportlab.pdfbase import pdfmetrics
from reportlab.pdfbase.ttfonts import TTFont
from reportlab.lib.colors import HexColor,white
import os,subprocess
BASE=Path(__file__).resolve().parent
fonts=Path(os.environ['WINDIR'])/'Fonts'
pdfmetrics.registerFont(TTFont('Diagram',str(fonts/'arial.ttf')))
pdfmetrics.registerFont(TTFont('DiagramBold',str(fonts/'arialbd.ttf')))
INK=HexColor('#171717')
GRAY=HexColor('#eeeeee')
LINE=HexColor('#707070')

class Drawing:
 def __init__(self,n,w,h):
  self.n=n;self.w=w;self.h=h
  self.path=BASE/('figure-'+str(n)+'.pdf')
  self.pdf=canvas.Canvas(str(self.path),pagesize=(w,h),invariant=True)
  self.pdf.setStrokeColor(INK);self.pdf.setFillColor(INK);self.pdf.setLineWidth(1)
  self.pdf.setLineJoin(0)
 def y(self,v):return self.h-v
 def label(self,x,y,text,size=10,bold=False,align='center'):
  f='DiagramBold' if bold else 'Diagram'
  self.pdf.setFont(f,size);self.pdf.setFillColor(INK)
  for i,line in enumerate(text.split('\n')):
   yy=self.y(y+i*(size+2.5))
   write={'center':self.pdf.drawCentredString,'left':self.pdf.drawString,'right':self.pdf.drawRightString}[align]
   write(x,yy,line)
 def center(self,x,y,text,size=10,bold=False):
  count=text.count('\n')
  self.label(x,y+size*.32-count*(size+2.5)/2,text,size,bold)
 def box(self,x,y,w,h,text,fill=white,fs=10,bold=False,dashed=False):
  p=self.pdf;p.setFillColor(fill)
  if dashed:p.setDash(4,3)
  p.roundRect(x-w/2,self.y(y+h/2),w,h,6,stroke=1,fill=1)
  p.setDash()
  self.center(x,y,text,fs,bold)
 def rect(self,x,y,w,h,fill=None):
  p=self.pdf
  if fill is not None:p.setFillColor(fill)
  p.rect(x,self.y(y+h),w,h,stroke=1,fill=fill is not None)
 def circle(self,x,y,r,fill=white):
  p=self.pdf;p.setFillColor(fill)
  p.circle(x,self.y(y),r,stroke=1,fill=1)
 def start(self,x,y):self.circle(x,y,5.8,INK)
 def end(self,x,y):
  self.circle(x,y,7.8)
  self.circle(x,y,4.9,INK)
 def diamond(self,x,y,w=29,h=15):
  p=self.pdf;p.setFillColor(white)
  a=p.beginPath();a.moveTo(x-w,self.y(y));a.lineTo(x,self.y(y-h));a.lineTo(x+w,self.y(y));a.lineTo(x,self.y(y+h));a.close()
  p.drawPath(a,stroke=1,fill=1)
 def pathline(self,pts,dashed=False,end=None,width=1):
  p=self.pdf; p.setStrokeColor(INK);p.setLineWidth(width)
  if dashed:p.setDash(4,3)
  a=p.beginPath();a.moveTo(pts[0][0],self.y(pts[0][1]))
  for x,y in pts[1:]:a.lineTo(x,self.y(y))
  p.drawPath(a);p.setDash()
  if end:
   tx,ty=pts[-1];px,py=pts[-2]
   dx,dy=tx-px,ty-py
   l=hypot(dx,dy);ux,uy=dx/l,dy/l
   ax,ay=tx-6*ux,ty-6*uy
   k=2.45
   x1,y1=ax+k*uy,ay-k*ux
   x2,y2=ax-k*uy,ay+k*ux
   marker=p.beginPath();marker.moveTo(x1,self.y(y1));marker.lineTo(tx,self.y(ty));marker.lineTo(x2,self.y(y2))
   if end=='filled':marker.close();p.setFillColor(INK)
   p.drawPath(marker,stroke=1,fill=end=='filled')
 def arrow(self,*pts):self.pathline(pts,end='filled')
 def dependency(self,*pts):self.pathline(pts,dashed=True,end='open')
 def guide(self,*pts):self.pathline(pts,width=.65)
 def lanes(self,left,right,split):
  self.rect(4,4,self.w-8,self.h-8)
  self.rect(4,4,self.w-8,23,GRAY)
  self.guide((split,4),(split,self.h-4))
  self.center((split+4)/2,15,left,11,True)
  self.center((split+self.w-4)/2,15,right,11,True)
 def render(self):
  self.pdf.showPage();self.pdf.save()
  target=self.path.with_suffix('')
  subprocess.run(['pdftoppm','-f','1','-l','1','-singlefile','-r','295','-png',str(self.path),str(target)],check=True)
  return target.with_suffix('.png')

# UML activity. The partition records who acts on each step.

def match():
 d=Drawing(1,434,499);d.lanes('Players','Host',171)
 d.arrow((85,49),(85,67))
 d.arrow((151,83),(215,83))
 d.arrow((290,99),(290,119))
 d.arrow((320,134),(394,134),(394,166))
 d.arrow((394,196),(394,215))
 d.arrow((290,149),(290,180))
 d.arrow((290,212),(290,248))
 d.arrow((290,280),(290,310))
 d.arrow((262,326),(220,326),(220,356))
 d.arrow((318,326),(367,326),(367,356))
 d.arrow((220,386),(220,412),(283,412))
 d.arrow((367,386),(367,412),(303,412))
 d.arrow((293,420),(293,435))
 d.arrow((293,459),(293,471))
 d.start(85,43)
 d.box(85,83,132,32,'Request Research\nFacility match')
 d.box(290,83,150,32,'Validate mode and roster')
 d.diamond(290,134,30,15)
 d.label(283,114,'May the Host start?',9,align='right')
 d.label(297,170,'[eligible]',9,align='left')
 d.label(382,126,'[ineligible]',9,align='right')
 d.box(394,181,60,30,'Reject start',fs=8.9)
 d.end(394,223)
 d.box(290,196,138,32,'Run Zones 1\u20133')
 d.box(290,264,150,32,'Evaluate terminal\nmatch event')
 d.diamond(290,326,28,16)
 d.label(283,304,'Any accepted escape?',9,align='right')
 d.label(236,319,'[yes]',9)
 d.label(348,319,'[no]',9)
 d.box(220,371,82,30,'Record Win')
 d.box(367,371,82,30,'Record Lose')
 d.diamond(293,412,10,8)
 d.box(293,447,166,24,'Submit outcome to Backend',fs=9)
 d.end(293,479)
 d.render()

# UML activity. Objectives are arranged in the order validated by the Host.
def objectives():
 d=Drawing(4,434,590);d.lanes('Player / Team','Host',207)
 d.arrow((318,48),(318,60))
 d.arrow((318,88),(318,98),(105,98),(105,111))
 d.arrow((105,151),(105,169),(275,169))
 d.arrow((347,169),(408,169),(408,133),(185,133))
 d.arrow((311,185),(311,212),(179,212))
 d.arrow((105,225),(105,241))
 d.arrow((105,271),(105,284))
 d.arrow((179,300),(242,300))
 d.arrow((311,315),(311,342),(178,342))
 d.arrow((105,358),(105,371),(252,371))
 d.arrow((310,387),(310,408),(177,408))
 d.arrow((105,425),(105,440))
 d.arrow((177,456),(252,456))
 d.arrow((310,472),(310,503),(177,503))
 d.arrow((105,519),(105,541),(252,541))
 d.arrow((310,557),(310,567))
 d.start(318,42)
 d.box(318,74,123,28,'Open Zone 1')
 d.box(105,131,160,40,'Deposit four Energy Cores\n(two per Sector Box)')
 d.diamond(311,169,36,16)
 d.label(304,145,'Both boxes complete?',9)
 d.label(402,162,'[not complete]',9,align='right')
 d.label(301,202,'[complete]',9,align='right')
 d.box(105,212,148,26,'Find Security Terminal')
 d.box(105,256,148,30,'Repair four Relays\n(A1, A2, B1, B2)')
 d.box(105,300,148,32,'Complete Security Hold')
 d.box(311,300,138,30,'Issue authorization code')
 d.box(105,342,146,32,'Use code at both\nDistribution Panels')
 d.box(310,371,116,32,'Open Zone 3')
 d.box(105,408,144,34,'Escort Spacefrigate\nand replenish fuel')
 d.box(105,456,144,32,'Charge Spacefrigate\nat the dock')
 d.box(310,456,116,32,'Start Final Hunt\nand escape window')
 d.box(105,503,144,32,'Request escape')
 d.box(310,541,116,32,'Validate and record\neligible escape')
 d.end(310,575)
 d.render()

# Windows screen flow. Nodes are screens, edge labels are actions and guards.
def navigation():
 d=Drawing(8,434,469)
 d.arrow((226,22),(226,40))
 d.arrow((293,51),(385,51),(385,67),(293,67))
 d.arrow((159,58),(124,58),(124,122))
 d.arrow((94,140),(55,140),(55,46),(159,46))
 d.arrow((226,75),(226,191))
 d.arrow((125,158),(125,206),(160,206))
 d.arrow((292,206),(355,206),(355,264))
 d.arrow((160,216),(79,216),(79,233))
 d.arrow((226,222),(226,262))
 d.arrow((226,296),(226,339))
 d.arrow((226,373),(226,419))
 d.arrow((160,435),(41,435),(41,279),(160,279))
 d.start(226,16)
 d.box(226,57,134,34,'UI-01 \u00b7 Login / Register',GRAY)
 d.box(125,140,124,36,'UI-02 \u00b7 Legal Agreements',GRAY)
 d.box(226,206,132,32,'UI-03 \u00b7 Main Menu',GRAY)
 d.box(226,279,132,34,'UI-04 \u00b7 Private Lobby',GRAY)
 d.box(79,250,116,34,'UI-11 \u00b7 Settings /\nVoice',GRAY)
 d.box(355,281,112,34,'UI-10 \u00b7 Shop /\nOwned Items',GRAY)
 d.box(226,356,132,34,'UI-06 \u00b7 Match HUD',GRAY)
 d.box(226,435,132,32,'UI-08 \u00b7 Results',GRAY)
 d.label(350,43,'[invalid credentials]',9)
 d.label(118,84,'Sign in',9,align='right')
 d.label(117,97,'[review due]',9,align='right')
 d.label(51,95,'Decline',9,align='right')
 d.label(233,115,'Sign in',9,align='left')
 d.label(233,128,'[policy current]',9,align='left')
 d.label(118,182,'Accept current',9,align='right')
 d.label(118,195,'policies',9,align='right')
 d.label(129,214,'Settings',8.5,align='right')
 d.label(365,241,'Open shop',9,align='left')
 d.label(234,246,'Create / Join',9,align='left')
 d.label(235,315,'Host starts match',9,align='left')
 d.label(235,328,'[eligible roster]',9,align='left')
 d.label(234,400,'Present result',9,align='left')
 d.label(49,376,'Return / Retry',9,align='left')
 d.render()

def component(d,x,y,w,h,text):
 d.rect(x,y,w,h,GRAY)
 d.center(x+w/2,y+21,text[0],11,True)
 d.center(x+w/2,y+h*.70,'\n'.join(text[1:]),9.2)
 d.rect(x+w-16,y+6,10,8,white)
 d.rect(x+w-18,y+7,5,2.4,white)
 d.rect(x+w-18,y+11,5,2.4,white)

# UML component view scoped to the GDD game runtime and persistent results.
def integration():
 d=Drawing(16,434,385)
 d.rect(10,25,308,351)
 d.rect(10,10,124,15,white);d.label(17,21,'ECHO PROTOCOL',10,True,align='left')
 component(d,23,64,128,69,['Player / Admin Web','Next.js','Player and admin operations'])
 component(d,168,64,128,69,['Windows Game','Unity / C#','Host controls match','Peers send input'])
 component(d,351,66,80,64,['Photon Cloud','Photon Fusion','Session relay'])
 d.label(389,58,'\u00abexternal system\u00bb',8)
 component(d,103,218,147,63,['Backend API','ASP.NET Core','Validate and persist results'])
 p=d.pdf
 p.setFillColor(GRAY)
 p.ellipse(111,d.y(368),242,d.y(348),stroke=1,fill=1)
 p.setFillColor(GRAY)
 p.rect(111,d.y(358),131,35,stroke=0,fill=1)
 d.guide((111,323),(111,358));d.guide((242,323),(242,358))
 p.setFillColor(GRAY)
 p.ellipse(111,d.y(330),242,d.y(317),stroke=1,fill=1)
 d.center(177,341,'PostgreSQL',10,True)
 d.center(177,355,'Results, wallet and inventory',8.6)
 d.pathline(((172,218),(172,195)))
 d.circle(172,190,4.7)
 d.dependency((84,133),(84,190),(167,190))
 d.dependency((249,133),(249,190),(177,190))
 d.label(91,166,'HTTP / JSON',9,align='left')
 d.label(91,179,'(sync)',9,align='left')
 d.label(254,163,'HTTPS / JSON',9,align='left')
 d.label(254,176,'(sync)',9,align='left')
 d.label(180,208,'REST API',9,align='left')
 d.pathline(((351,102),(342,102)))
 d.circle(337,102,4.7)
 d.dependency((296,102),(329,102))
 d.label(382,151,'Fusion state / RPCs',8.8)
 d.label(382,164,'(async)',8.8)
 d.circle(177,306,4.7)
 d.pathline(((177,311),(177,317)))
 d.dependency((177,281),(177,301))
 d.label(185,294,'SQL / TCP (sync)',9,align='left')
 d.render()

# UML state machine. Initial and final pseudostates are outside the runtime enum.
def stalker():
 d=Drawing(17,434,588)
 p=d.pdf;p.roundRect(7,d.y(543),420,502,9,stroke=1,fill=0)
 d.label(18,59,'Expedition Stalker',11,True,align='left')
 d.guide((7,65),(427,65))
 d.start(111,15)
 d.arrow((111,21),(111,41))
 d.start(111,82)
 d.arrow((111,88),(111,104))
 d.end(344,574)
 d.arrow((344,543),(344,566))
 d.label(350,557,'Despawned()',9,align='left')
 # PATROL <-> DETECT
 d.arrow((159,110),(293,110))
 d.arrow((293,135),(159,135))
 d.label(225,103,'Target observed [eligible]',9)
 d.label(225,151,'Detection decays [meter empty]',9)
 # PATROL <-> SEARCH
 d.arrow((87,142),(87,246))
 d.arrow((136,246),(136,142))
 d.label(82,190,'Noise or light',9,align='right')
 d.label(82,204,'[clue valid]',9,align='right')
 d.label(142,193,'Search expires',9,align='left')
 d.label(142,207,'[target not reacquired]',9,align='left')
 # DETECT -> CHASE, SEARCH -> DETECT
 d.arrow((363,142),(363,246))
 d.label(368,161,'Detection',8.1,align='left')
 d.label(368,172,'confirmed',8.1,align='left')
 d.label(368,183,'[threshold',8.1,align='left')
 d.label(368,194,'reached]',8.1,align='left')
 d.arrow((141,246),(141,237),(309,237),(309,142))
 d.label(221,230,'Target reacquired [visible]',9)
 # CHASE -> SEARCH
 d.arrow((293,265),(159,265))
 d.label(225,258,'Target lost [grace elapsed]',9)
 # CHASE -> ATTACK -> RECOVER
 d.arrow((365,284),(365,414))
 d.label(371,347,'Attack',8.5,align='left')
 d.label(371,359,'[in range]',8.5,align='left')
 d.arrow((293,434),(159,434))
 d.label(225,449,'Attack resolves [hit or miss]',9)
 # RECOVER -> CHASE, SEARCH, PATROL, or DETECT
 d.arrow((159,423),(208,423),(208,337),(311,337),(311,284))
 d.label(247,313,'Recovery elapsed',9)
 d.label(252,326,'[current target visible]',9)
 d.arrow((106,414),(106,284))
 d.label(98,331,'Recovery elapsed',8.2,align='right')
 d.label(98,344,'[not visible;',8.2,align='right')
 d.label(98,356,'position known]',8.2,align='right')
 d.arrow((63,448),(23,448),(23,129),(63,129))
 d.label(100,467,'Recovery elapsed',8.0,align='right')
 d.label(100,478,'[no visible target or clue]',8.0,align='right')
 d.arrow((111,452),(111,511),(412,511),(412,123),(389,123))
 d.label(269,504,'Recovery elapsed [no current sight or clue; new target visible]',8.8)
 for x,y,label in ((111,123,'PATROL'),(341,123,'DETECT'),(111,265,'SEARCH'),(341,265,'CHASE'),(111,433,'RECOVER'),(341,433,'ATTACK')):
  d.box(x,y,96,38,label,white,10.2,True)
 d.render()

if __name__ == '__main__':
 import argparse
 figures = {1: match, 4: objectives, 8: navigation, 16: integration, 17: stalker}
 parser = argparse.ArgumentParser(description='Render the editable GDD diagram sources. Requires ReportLab, Arial and pdftoppm.')
 parser.add_argument('figure', type=int, nargs='*', help='Figure number. Omit to render all five diagrams.')
 args = parser.parse_args()
 for number in args.figure or figures:
  if number not in figures:
   parser.error(f'unknown figure {number}. Choose 1, 4, 8, 16 or 17.')
  figures[number]()
