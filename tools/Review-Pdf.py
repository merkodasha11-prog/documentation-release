import json, subprocess, sys
from pathlib import Path
from pypdf import PdfReader
from PIL import Image, ImageOps, ImageDraw

path=Path(sys.argv[1])
out=Path(sys.argv[2]); out.mkdir(parents=True,exist_ok=True)
reader=PdfReader(path)
pages=[]
for n,page in enumerate(reader.pages,1):
    width,height=map(float,(page.mediabox.width,page.mediabox.height))
    rotation=int(page.get('/Rotate',0))%360
    if rotation%180: width,height=height,width
    pages.append({'page':n,'visual_mm':[round(width*25.4/72,2),round(height*25.4/72,2)],'rotation':rotation})
subprocess.run(['pdftoppm','-r','80','-png',str(path),str(out/'page')],check=True)
files=sorted(out.glob('page-*.png'))
width,height=850,650
contact=Image.new('RGB',(width*2,height*((len(files)+1)//2)), '#dfe5ec')
draw=ImageDraw.Draw(contact)
for i,file in enumerate(files):
    with Image.open(file) as image:
        image=ImageOps.contain(image.convert('RGB'),(width-24,height-48))
        x=(i%2)*width+(width-image.width)//2; y=(i//2)*height+35
        contact.paste(image,(x,y))
        draw.text(((i%2)*width+16,(i//2)*height+10),f'Page {i+1} / {len(files)}',fill='black')
contact.save(out/'contact.png')
report={'path':str(path),'pages':pages,'contact':str(out/'contact.png')}
(out/'review.json').write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf-8')
print(json.dumps(report,ensure_ascii=False,indent=2))
