"""Rebuild only synthetic desktop fixtures. No network or personal documents."""
from pathlib import Path
import hashlib
from reportlab.pdfgen.canvas import Canvas
from reportlab.lib.utils import ImageReader
from reportlab.pdfbase import pdfmetrics
from reportlab.pdfbase.cidfonts import UnicodeCIDFont
from PIL import Image, ImageDraw
from pypdf import PdfReader

root = Path(__file__).resolve().parents[1]/'src/ResearchWorkbench.Desktop/Samples'
root.mkdir(exist_ok=True)
b = "Measuring Drift in Diffusion Models"
pdfmetrics.registerFont(UnicodeCIDFont("STSong-Light"))
for code,title,pages in [('A','Reading Diffusion Trajectories',18),('B',b,9),
        ('Final',b,12),('C','An Audit of Model Updates',3),('D','扩散模型评估方法综述',2),('E','Scan',1)]:
    folder = root/code
    folder.mkdir(exist_ok=True)
    pdf = folder/'paper.pdf'
    c = Canvas(str(pdf),pagesize=(450,660),invariant=1)
    c.setTitle(title)
    c.setAuthor("Research Workbench")
    for n in range(1,pages+1):
        if code=='E':
            pic = Image.new("RGB",(450,660),"white")
            ImageDraw.Draw(pic).text((90,300),"IMAGE ONLY",fill='black',font_size=32)
            c.drawImage(ImageReader(pic),0,0)
            c.showPage()
            break
        c.setFillColorRGB(.08,.32,.56)
        c.rect(32,612,22,4,fill=1,stroke=0)
        c.setFont('Helvetica-Bold',9)
        c.drawString(32,587,'RESEARCH WORKBENCH    /    SYNTHETIC PAPER     '+code.upper())
        c.setFillColorRGB(.08,.16,.23)
        c.setFont("STSong-Light" if code=="D" else "Helvetica-Bold",19 if code!='Final' else 15)
        c.drawString(32,540,title)
        c.setFont('Helvetica',11)
        c.drawString(32,508,'A local reading exercise   /   '+('Published edition' if code=='Final' else 'Working notes'))
        c.setStrokeColorRGB(.77,.82,.87)
        c.line(32,478,418,478)
        c.setFont('Helvetica-Bold',14)
        c.drawString(32,438,f'{n:02}     '+('Following a reference' if code=='A' else 'Observing a trajectory'))
        c.setFont('Helvetica',11)
        for k,line in enumerate(['Consider two runs that start from the same state. A small difference',
                                 'in the first step may persist across several observations. To compare',
                                 'the runs, record both the time step and the measured displacement.']):
            c.drawString(32,408-k*17,line)
        c.setFillColorRGB(.92,.96,.99)
        c.roundRect(32,252,386,80,6,stroke=0,fill=1)
        c.setFillColorRGB(.06,.3,.55)
        c.setFont('Helvetica-Bold',9)
        c.drawString(45,309,'REFERENCE   /   12' if code=='A' else 'OBSERVATION')
        c.setFont('Helvetica-Bold',15)
        c.drawString(45,276,b if code=='A' and n==7 else '[12]' if code=='A' else 'Step %02d   /   Displacement %.2f'%(n,n*.13))
        c.setFont('Helvetica',11)
        c.drawString(32,203,'Keep the original page open while checking the cited work.')
        if code=='A' and n==7:
            c.drawString(32,153,'External link for the navigation test')
            c.linkURL('https://outside.invalid/paper',(32,150,215,166),relative=0)
        c.line(32,60,418,60)
        c.setFont('Helvetica',9)
        c.drawString(32,38,'Fictional example for offline testing')
        c.drawRightString(418,38,f'{n:02}    /    {pages:02}')
        c.showPage()
    c.save()
    r=PdfReader(pdf)
    assert len(r.pages)==pages
    if code=='A': assert b in r.pages[6].extract_text() and b not in r.pages[11].extract_text()
    if code=='B': assert "Step 07" in r.pages[6].extract_text()
(root/'copy.pdf').write_bytes((root/'B/paper.pdf').read_bytes())
(root/'broken.pdf').write_bytes((root/'copy.pdf').read_bytes()[:-220])
c=Canvas(str(root/'locked.pdf'),invariant=1,encrypt='fixture')
c.drawString(64,640,'Synthetic locked document')
c.save()
(root/'login.pdf').write_bytes(b'<!DOCTYPE html><title>Login</title>')
(root/'sample.caj').write_bytes(b'CAJ\x00test')
(root/'other.txt').write_text('Synthetic non-PDF',encoding='utf-8')
(root/'citation.bib').write_text('@article{b, title={'+b+'}, author={Li, Ming and 陈雪}, year={2024}, doi={10.5555/demo-b}}',encoding='utf-8')
(root/'sample.ris').write_text('TY  - JOUR\nTI  - 扩散模型评估方法综述\nAU  - 陈雪\nAU  - Li, Ming\nER  -\n',encoding='utf-8')
(root/'sha256.txt').write_text(''.join(hashlib.sha256(p.read_bytes()).hexdigest()+'  '+p.relative_to(root).as_posix()+'\n'
    for p in sorted(root.rglob('*')) if p.is_file() and p.name!='sha256.txt'),encoding='utf-8')
