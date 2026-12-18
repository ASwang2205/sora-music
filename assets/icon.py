"""Rebuild the original Sora icon with Pillow and numpy."""
from pathlib import Path
import numpy as np
from PIL import Image, ImageDraw, ImageFilter

root = Path(__file__).resolve().parent
s = 5
n = 256*s
y,x = np.mgrid[0:n,0:n].astype('float32')/s

def layer(rgb,mask):
    a = Image.fromarray(np.broadcast_to(np.clip(rgb,0,255),(n,n,3)).astype('uint8'))
    a.putalpha(mask)
    return a

def glow(cx,cy,r):
    return np.exp(-((x-cx)**2+(y-cy)**2)/r**2)[:,:,None]

def mask(): return Image.new('L',(n,n))
def rounded(b,r):
    m=mask(); ImageDraw.Draw(m).rounded_rectangle(tuple(i*s for i in b),r*s,fill=255);return m

def bez(a,b,c,d):
    t=np.linspace(0,1,70)[:,None]
    return ((1-t)**3*a+3*(1-t)**2*t*b+3*(1-t)*t**2*c+t**3*d).tolist()

def shape(m,pts):
    ImageDraw.Draw(m).polygon([(round(a*s),round(b*s)) for a,b in pts],fill=255)

base=layer([120,129,210]+glow(28,0,165)*[80,68,46]-glow(150,270,180)*[70,79,96],rounded((5,5,251,251),60))
colors=[21,21,54]+glow(52,11,148)*[87,61,162]+glow(238,220,118)*[3,91,105]+glow(110,241,112)*[36,6,69]
base.alpha_composite(layer(colors,rounded((8,8,248,248),57)))
mark=mask();pen=ImageDraw.Draw(mark)
for cx,top,bottom in [(44,119,142),(70,94,162),(96,72,133)]:
    pen.rounded_rectangle(((cx-8)*s,top*s,(cx+8)*s,bottom*s),8*s,fill=255)
shape(mark,bez([113,165],[118,160],[130,157],[140,157])+[[140,69]]+bez([140,69],[140,51],[156,45],[166,60])+bez([166,60],[182,82],[226,79],[216,137])+bez([216,137],[212,148],[203,147],[201,139])+bez([201,139],[197,116],[178,115],[166,107])+[[166,177]]+bez([166,177],[165,207],[111,225],[98,200])+bez([98,200],[91,188],[101,172],[113,165]))
# A small four-point star sits in the open sky above the first beat.
pts=[]
for i in range(4):
    for a,b in bez([0,-13],[2,-3],[3,-2],[13,0]):
        for _ in range(i):a,b=-b,a
        pts.append((52+a,62+b))
shape(mark,pts)
shadow=mask();shadow.paste(mark,(0,s*4));base.alpha_composite(layer([12,6,45],shadow.filter(ImageFilter.GaussianBlur(5*s)).point(lambda z:z*0.43)))
t=np.clip((y-72)/139+(126-x)/450,0,1)[:,:,None]
base.alpha_composite(layer((1-t)*[254,251,255]+t*[87,248,210],mark))
base=base.resize((512,512),Image.Resampling.LANCZOS)
base.save(root/'sora.png')
base.save(root/'sora.ico',sizes=[(v,v) for v in (16,20,24,32,40,48,64,96,128,256)])
