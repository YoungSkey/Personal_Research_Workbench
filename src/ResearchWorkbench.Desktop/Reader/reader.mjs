import { getDocument, GlobalWorkerOptions, TextLayer } from "./pdf.mjs";
import {hitStroke,createBookmarkEditor} from "./reader-tools.mjs";
GlobalWorkerOptions.workerSrc = "./pdf.worker.mjs";
const bridge=chrome.webview, stack=document.getElementById("pages");
let current,data,doc,task,main,pendingFind,busy=false;
let tool="",drawing,annotations=[],layout,frame;
const hosts=new Map(),colors={Gold:"#ffce28",Blue:"#2883eb",Mint:"#19af80",Rose:"#ef5079"};
const clamp=(x,a,b)=>Math.min(b,Math.max(a,x));
function post(kind, fields={}) {
    if(current)bridge.postMessage({v:1,session:current.session,id:current.id,kind,...fields});
}
const bookmarks=createBookmarkEditor(post);
function box([x,y],[r,b]){
    return {Left:Math.min(x,r),Bottom:Math.min(y,b),Right:Math.max(x,r),Top:Math.max(y,b)};
}
function point(host,x,y){
    const page=host.getBoundingClientRect(),v=host.viewport,b=host.bounds;
    const [px,py]=v.convertToPdfPoint((x-page.left)*v.width/page.width,(y-page.top)*v.height/page.height);
    return [clamp(px,b.Left,b.Right),clamp(py,b.Bottom,b.Top)];
}
function selectedGeometry(){
    const selection=getSelection();
    if(!selection.rangeCount || busy || !main)return;
    const range=selection.getRangeAt(0);
    const host=selection.anchorNode?.parentElement?.closest("main");
    if(!host?.ready || !host.contains(selection.focusNode))return;
    activate(host);
    const rects=[...range.getClientRects()];
    if(rects.length>100)return;
    const Boxes=rects.map(r=>box(point(host,r.left,r.top),point(host,r.right,r.bottom)))
        .filter(b=>b.Right>b.Left && b.Top>b.Bottom);
    if(Boxes.length)return {Version:1,Bounds:host.bounds,Boxes};
}
function reportSelection(text){
    const geometry=selectedGeometry();
    if(geometry)post("selection",{text,...offsets(),page:current.page,geometry});
}
function annotate(action,text){
    const geometry=selectedGeometry();
    if(!geometry){post("tooLarge");return;}
    post("annotate",{action,page:current.page,text,geometry});
}
function line(host,ink,color,parent){
    const ns="http://www.w3.org/2000/svg",svg=document.createElementNS(ns,"svg");
    const v=host.viewport;
    svg.setAttribute("viewBox","0 0 "+v.width+" "+v.height);
    const stroke=document.createElementNS(ns,"polyline");
    stroke.setAttribute("stroke",color);
    stroke.setAttribute("fill","none");
    stroke.setAttribute("stroke-linecap","round");
    stroke.setAttribute("stroke-linejoin","round");
    stroke.setAttribute("stroke-width",Math.max(1.25,2.2*v.scale));
    stroke.setAttribute("points",ink.map(p=>v.convertToViewportPoint(p.X,p.Y).join(",")).join(" "));
    svg.append(stroke);
    parent.append(svg);
    return stroke;
}
function paint(host,focus){
    if(!host.ready)return;
    const marks=host.marks,v=host.viewport;
    marks.replaceChildren();
    let first;
    for(const item of annotations){
        if(item.page!==host.number)continue;
        const color=colors[item.color];
        for(const b of item.boxes){
            let node;
            if(item.bookmark){
                const [x,y]=v.convertToViewportPoint(b.Left,b.Top);
                node=document.createElement("button");
                node.className="pin";
                node.style.setProperty("--pin",color);
                node.style.left=clamp(x-22,0,v.width-22)+"px";
                node.style.top=clamp(y-12,0,v.height-26)+"px";
                node.title=item.content;
                node.setAttribute("aria-label","编辑书签 · "+item.content);
                node.onclick=()=>{
                    if(busy || tool)return;
                    activate(host);
                    bookmarks.open(host,{Version:1,Bookmark:true,Boxes:[b],Bounds:host.bounds},item.quote,"bookmark",item);
                };
                marks.append(node);
            }else if(item.ink)node=line(host,item.ink,color,marks);
            else{
                const [x,y]=v.convertToViewportPoint(b.Left,b.Bottom);
                const [r,t]=v.convertToViewportPoint(b.Right,b.Top);
                node=document.createElement("div");
                Object.assign(node.style,{left:Math.min(x,r)+"px",top:Math.min(y,t)+"px",
                    width:Math.abs(x-r)+"px",height:Math.abs(y-t)+"px",
                    background:color+(item.kind==="Area"?"24":"65"),
                    border:item.kind==="Area"?"2px solid "+color:"none"});
                marks.append(node);
            }
            node.dataset.mark=item.id;
            if(focus===item.id){first??=node;node.classList.add("flash");}
        }
    }
    if(first){first.scrollIntoView({block:"center",inline:"center"});post("scroll",offsets());}
}
function resetStroke(){
    drawing?.host.area.replaceChildren();
    drawing=null;
}
function setTool(value){
    resetStroke();
    tool=value;
    menu.hidden=true;
    getSelection()?.removeAllRanges();
    for(const h of hosts.values()){h.area.hidden=!tool;h.area.dataset.tool=tool;}
    post("toolState",{value:tool});
}
function installDrawing(host){
    const area=host.area;
    area.hidden=!tool;
    area.dataset.tool=tool;
    function erase(e){
        const here=point(host,e.clientX,e.clientY),hits=drawing.hits;
        const scale=host.viewport.scale,radius=7/scale+1.1;
        for(const item of annotations){
            if(item.page!==host.number || !item.ink || hits.has(item.id) || hits.size>=256)continue;
            if(hitStroke(item.ink,drawing.last||here,here,radius))
                hits.set(item.id,{mark:item.id,revision:item.revision});
        }
        drawing.last=here;
    }
    function extend(e){
        if(!drawing || drawing.host!==host || drawing.pointer!==e.pointerId)return;
        const [x,y]=point(host,e.clientX,e.clientY);
        const points=drawing.points,last=points.at(-1);
        if(last && Math.hypot(last.X-x,last.Y-y)*host.viewport.scale<1)return;
        // Keep both endpoints when reducing long strokes to the bounded bridge payload.
        if(points.length>=480)drawing.points=points.filter((_,i)=>i%2===0);
        drawing.points.push({X:x,Y:y});
    }
    area.onpointerdown=e=>{
        if(busy || !tool || !host.ready || drawing || e.button!==0)return;
        activate(host);
        if(tool==="bookmark"){
            const [x,y]=point(host,e.clientX,e.clientY),b=host.bounds;
            const anchor={Left:clamp(x,b.Left,b.Right-.5),Top:clamp(y,b.Bottom+.5,b.Top),
                Right:Math.min(x+.5,b.Right),Bottom:Math.max(y-.5,b.Bottom)};
            setTool("");
            bookmarks.open(host,{Version:1,Bookmark:true,Boxes:[anchor],Bounds:host.bounds},"","bookmark");
            return;
        }
        drawing={host,pointer:e.pointerId,points:[],x:e.clientX,y:e.clientY};
        if(tool==="eraser"){drawing.hits=new Map();erase(e);}
        extend(e);
        if(tool==="area")area.replaceChildren(document.createElement("div"));
        if(e.isTrusted)area.setPointerCapture(e.pointerId);
    };
    area.onpointermove=e=>{
        if(drawing?.host!==host || drawing.pointer!==e.pointerId)return;
        if(tool==="eraser"){erase(e);return;}
        if(tool==="pen"){
            extend(e);
            area.replaceChildren();
            line(host,drawing.points,colors.Blue,area);
        }else{
            const r=area.getBoundingClientRect();
            Object.assign(area.firstChild.style,{left:Math.min(e.clientX,drawing.x)-r.left+"px",top:Math.min(e.clientY,drawing.y)-r.top+"px",
                width:Math.abs(e.clientX-drawing.x)+"px",height:Math.abs(e.clientY-drawing.y)+"px"});
        }
    };
    area.onpointerup=e=>{
        if(drawing?.host!==host || drawing.pointer!==e.pointerId)return;
        if(tool==="eraser"){
            erase(e);
            const targets=[...drawing.hits.values()];
            if(targets.length)post("erase",{page:host.number,targets});
            setTool("");
            return;
        }
        extend(e);
        const {points,x,y}=drawing,b=host.bounds;
        const geometry={Version:1,Bounds:b,Boxes:[]};
        if(tool==="pen" && points.length>1){
            const xs=points.map(p=>p.X),ys=points.map(p=>p.Y);
            geometry.Ink=points;
            geometry.Boxes=[{Left:Math.max(b.Left,Math.min(...xs)-1),Right:Math.min(b.Right,Math.max(...xs)+1),
                Bottom:Math.max(b.Bottom,Math.min(...ys)-1),Top:Math.min(b.Top,Math.max(...ys)+1)}];
        }else if(tool==="area" && Math.abs(x-e.clientX)>3 && Math.abs(y-e.clientY)>3){
            geometry.Boxes=[box(point(host,x,y),point(host,e.clientX,e.clientY))];
        }
        const action=tool;
        setTool("");
        if(geometry.Boxes.length){
            if(action==="area")bookmarks.open(host,geometry,"","area");
            else if(action==="pen")post("annotate",{action:"ink",page:host.number,text:"",geometry});
        }
    };
    area.onpointercancel=resetStroke;
}
addEventListener("keydown",e=>{
    if(e.isComposing || e.keyCode===229)return;
    if(e.key==="Escape")setTool("");
    if(!e.ctrlKey || e.altKey || e.shiftKey || e.metaKey)return;
    const key=e.key.toLowerCase();
    if(key!=="f" && key!=="w")return;
    e.preventDefault();
    if(e.repeat)return;
    if(key==="f")window.findInPage();
    else post("closeTab");
});
function offsets(){
    return {page:main.number,x:clamp(scrollX/main.offsetWidth,0,1),
        y:clamp((scrollY-main.offsetTop+20)/main.offsetHeight,0,1)};
}
function activate(host){
    if(host===main || !host.ready || busy || drawing)return;
    main=host;
    current.page=host.number;
    post("viewport",{bounds:host.bounds,hasText:host.hasText,...offsets()});
}
function view(page,m){
    const vp=page.getViewport({scale:m.scale,rotation:(page.rotate+(m.rotation||0))%360});
    if(vp.width>16000 || vp.height>16000 || vp.width*vp.height>24000000)throw Error("Size");
    return vp;
}
// Use one measured height as an estimate. Correct offsets as different page sizes enter the viewport.
function topOf(n){
    let y=20+(n-layout.first)*layout.stride;
    for(const [i,delta] of layout.adjust)if(i<n)y+=delta;
    return y;
}
function arrange(){
    const lastHeight=layout.stride+(layout.adjust.get(layout.last)||0);
    const pad=current.continuous?Math.max(0,innerHeight-lastHeight-20):0;
    stack.style.height=(topOf(layout.last+1)+pad)+"px";
    for(const h of hosts.values())h.style.top=topOf(h.number)+"px";
}
function at(y){
    let a=layout.first,b=layout.last;
    while(a<b){const mid=Math.ceil((a+b)/2);if(topOf(mid)<=y)a=mid;else b=mid-1;}
    return a;
}
function discard(host){
    host.rendering?.cancel();
    host.remove();
    hosts.delete(host.number);
}
function reset(closeEditor=false){
    cancelAnimationFrame(frame);
    if(closeEditor)bookmarks.close();
    setTool("");
    for(const h of hosts.values())discard(h);
    main=layout=null;
    stack.style.height="0";
}
async function mount(n,m,page){
    const host=document.createElement("main");
    hosts.set(n,host);
    host.number=n;
    host.dataset.page=n;
    host.style.top=topOf(n)+"px";
    host.style.height=layout.stride-20+"px";
    host.style.width=layout.width+"px";
    host.innerHTML='<canvas></canvas><div class="textLayer"></div><div class="links"></div><div class="marks"></div><div class="area"></div>';
    host.marks=host.querySelector(".marks");
    host.area=host.querySelector(".area");
    if(!m.continuous){
        host.marks.id="marks";host.area.id="area";host.querySelector(".links").id="links";
    }
    installDrawing(host);
    stack.append(host);
    const live=()=>current===m && hosts.get(n)===host;
    page??=await doc.getPage(n);
    if(!live())return;
    const vp=host.viewport=view(page,m);
    host.bounds=box(page.view.slice(0,2),page.view.slice(2));
    const diff=vp.height+20-layout.stride;
    if(diff && !layout.adjust.has(n)){
        layout.adjust.set(n,diff);
        arrange();
        if(n<main?.number)scrollBy(0,diff);
    }
    host.style.width=vp.width+"px";
    host.style.height=vp.height+"px";
    host.style.setProperty("--total-scale-factor",String(vp.scale));
    host.style.setProperty("--scale-round-x","1px");
    host.style.setProperty("--scale-round-y","1px");
    const canvas=host.querySelector("canvas");
    const ratio=Math.min(devicePixelRatio,2,Math.sqrt((m.continuous?8000000:24000000)/(vp.width*vp.height)));
    canvas.width=Math.ceil(vp.width*ratio);
    canvas.height=Math.ceil(vp.height*ratio);
    host.rendering=page.render({canvas,viewport:vp,transform:[ratio,0,0,ratio,0,0]});
    await host.rendering.promise;
    if(!live())return;
    host.rendering=null;
    const text=await page.getTextContent();
    if(!live())return;
    host.hasText=text.items.some(i=>i.str?.trim());
    await new TextLayer({textContentSource:text,container:host.querySelector(".textLayer"),viewport:vp}).render();
    for(const item of await page.getAnnotations()){
        if(item.subtype!=="Link" || !item.url || item.url.length>2048)continue;
        const [x,y]=vp.convertToViewportPoint(item.rect[0],item.rect[1]);
        const [r,b]=vp.convertToViewportPoint(item.rect[2],item.rect[3]);
        const button=document.createElement("button");
        button.title="检查外链";
        Object.assign(button.style,{left:Math.min(x,r)+"px",top:Math.min(y,b)+"px",width:Math.abs(r-x)+"px",height:Math.abs(b-y)+"px"});
        button.onclick=()=>post("link",{text:item.url});
        host.querySelector(".links").append(button);
    }
    if(!live())return;
    host.ready=true;
    host.onpointerdown=()=>activate(host);
    paint(host);
    if(!busy)schedule();
    return host;
}
function update(){
    if(busy || !main || drawing)return;
    if(current.continuous){
        const n=at(scrollY+21),end=Math.min(n+7,at(scrollY+innerHeight)+1);
        for(const h of hosts.values()){
            if(h!==main && (h.number<n-1 || h.number>end))discard(h);
        }
        for(let i=Math.max(layout.first,n-1);i<=Math.min(layout.last,end);i++){
            if(!hosts.has(i)){
                const m=current;
                mount(i,m).catch(error=>{
                    if(current===m && error.name!=="RenderingCancelledException" && hosts.has(i))
                        hosts.get(i).textContent="此页无法预览，请使用页码跳转重试。";
                });
            }
        }
        if(hosts.get(n)?.ready)activate(hosts.get(n));
    }
    post("scroll",offsets());
}
function schedule(){cancelAnimationFrame(frame);frame=requestAnimationFrame(update);}
async function show(m){
    busy=true;
    reset();
    const page=await doc.getPage(m.page);
    if(current!==m)return;
    const v=view(page,m);
    const span=m.continuous?Math.floor(14000000/(v.height+20)):0;
    layout={first:Math.max(1,m.page-span),last:Math.min(doc.numPages,m.page+span),width:v.width,stride:v.height+20,adjust:new Map()};
    arrange();
    const host=await mount(m.page,m,page);
    const meta=await doc.getMetadata();
    if(current!==m)return;
    main=host;
    scrollTo(m.x*host.offsetWidth,host.offsetTop-20+m.y*host.offsetHeight);
    busy=false;
    post("rendered",{bounds:host.bounds,pages:doc.numPages,title:String(meta.info?.Title||"").slice(0,1024),hasText:host.hasText,...offsets()});
    if(m.continuous)schedule();
    if(pendingFind?.session===m.session && pendingFind.page===m.page){pendingFind=null;nextMatch(false);}
}
bridge.addEventListener("message", async ({data:m})=>{
    if (m.v!==1) return;
    try {
        if(current && m.session===current.session && m.id===current.id){
            if(m.kind==="editorReady"){bookmarks.ready(m);return;}
            if(m.kind==="editorResult"){bookmarks.result(m);return;}
            if(m.kind==="editorOpen"){bookmarks.showExisting(m);return;}
        }
        if(current && m.session===current.session && m.id===current.id && !busy){
            if(m.kind==="marks"){
                annotations=m.list;
                for(const h of hosts.values())paint(h,m.focus);
                return;
            }
            if(m.kind==="tool"){if(bookmarks.visible)bookmarks.focus();else setTool(tool===m.value?"":m.value);return;}
        }
        if(m.kind==="close" && m.session===current?.session && m.id===current.id) {
            busy=true;
            reset(true);
            annotations=[];
            pendingFind=null;
            current=null;
            if(task) await task.destroy();
            task=doc=data=null;
            bridge.postMessage({v:1,kind:"closed",session:m.session,id:m.id});
        } else if(m.kind==="page" && m.session===current?.session && m.id===current.id && doc) {
            current=m;
            await show(m);
        } else if (m.kind==="begin") {
            current=m;
            busy=true;
            reset(true);annotations=[];pendingFind=null;
            if (task) await task.destroy();
            if(current!==m) return;
            data=new Uint8Array(m.length);
            post("read",{offset:0});
        } else if(m.session===current?.session && m.id===current.id && m.kind==="chunk") {
            const raw=atob(m.chunk);
            for(let i=0;i<raw.length;i++) data[m.offset+i]=raw.charCodeAt(i);
            const next=m.offset+raw.length;
            if(next<data.length) {post("read",{offset:next});return;}
            const loaded=current;
            task=getDocument({data,stopAtErrors:true,enableXfa:false,isEvalSupported:false,
                cMapUrl:"./cmaps/",cMapPacked:true,standardFontDataUrl:"./standard_fonts/",wasmUrl:"./wasm/",iccUrl:"./iccs/"});
            doc=await task.promise;
            if(current===loaded) await show(loaded);
        }
    } catch(e) {
        if(current?.session===m.session && e.name!=="RenderingCancelledException") post("error",{locked:e.name==="PasswordException"});
    }
});
const menu=document.getElementById("selection");
function placeMenu(){
    const sel=getSelection();
    if (!sel.rangeCount || sel.isCollapsed) {menu.hidden=true;return;}
    const rect=sel.getRangeAt(0).getBoundingClientRect();
    menu.hidden=false;
    menu.style.left=scrollX+Math.max(6,Math.min(innerWidth-menu.offsetWidth-12,rect.left))+"px";
    menu.style.top=scrollY+(rect.top>62?rect.top-54:rect.bottom+8)+"px";
}
menu.addEventListener("mousedown",e=>e.preventDefault());
menu.addEventListener("click",e=>{
    const action=e.target.dataset.action,sel=getSelection();
    if(!action || !sel.rangeCount)return;
    if(action==="bookmark"){
        const geometry=selectedGeometry();
        if(!geometry){post("tooLarge");return;}
        const text=String(sel).trim().slice(0,2048);
        sel.removeAllRanges();
        bookmarks.open(main,{Version:1,Bookmark:true,Boxes:[geometry.Boxes[0]],Bounds:geometry.Bounds},text,"bookmark");
    }else if(action==="comment"){
        const geometry=selectedGeometry();
        if(!geometry){post("tooLarge");return;}
        const text=String(sel).trim().slice(0,2048);
        sel.removeAllRanges();
        bookmarks.open(main,geometry,text,"comment");
    }else if(["mark","note"].includes(action)){
        annotate(action,String(sel).trim().slice(0,2048));
        sel.removeAllRanges();
    }else post(action,{text:String(sel).trim().slice(0,1024),...offsets()});
    menu.hidden=true;
});
addEventListener("resize",()=>{if(!menu.hidden)placeMenu();});
function selection(event){
    if(tool)return;
    if(menu.contains(event.target instanceof Node?event.target:null))return;
    const text=String(getSelection()).trim().slice(0,1024);
    if(text && !busy && !document.querySelector("#find")?.contains(document.activeElement)){
        placeMenu();
    } else menu.hidden=true;
}
addEventListener("mouseup",selection);
addEventListener("keyup",selection);
addEventListener("scroll",schedule);
addEventListener("resize",()=>{if(layout && current)arrange();schedule();});
let slide;
window.slidePage = dx => {
    if(!main)return;
    slide?.cancel();
    if (matchMedia("(prefers-reduced-motion: reduce)").matches) return;
    slide=main.animate([{transform:"translateX("+dx+"px)"},{transform:"translateX(0)"}],
        {duration:240,easing:"cubic-bezier(.2,.8,.2,1)"});
};
const bar=document.getElementById("find"), input=bar.querySelector("input");
window.findInPage=()=>{bar.hidden=false;input.focus();input.select();};
async function nextMatch(across=true){
    const value=input.value.trim().toLowerCase(), before=current;
    if(!value || !doc || busy)return;
    const spans=[...main.querySelectorAll(".textLayer span")];
    const hits=spans.filter(s=>s.textContent.toLowerCase().includes(value));
    const i=hits.findIndex(s=>s.classList.contains("hit"));
    const output=bar.querySelector("output");
    for(const s of spans)s.classList.remove("hit");
    if(across && i+1>=hits.length){
        output.textContent="查找中…";
        for(let j=1;j<doc.numPages;j++){
            const page=(before.page+j-1)%doc.numPages+1;
            const content=await (await doc.getPage(page)).getTextContent();
            if(bar.hidden || before!==current || input.value.trim().toLowerCase()!==value)return;
            if(content.items.some(t=>t.str?.toLowerCase().includes(value))){
                pendingFind={session:before.session,page};
                post("findPage",{page});
                return;
            }
        }
    }
    const n=hits.length?(i+1)%hits.length:0;
    output.textContent=hits.length?(n+1)+" / "+hits.length:"无匹配";
    if(hits.length){hits[n].classList.add("hit");hits[n].scrollIntoView({block:"center"});}
}
function dismiss(){
    bar.hidden=true;
    for(const s of stack.querySelectorAll(".hit"))s.classList.remove("hit");
}
input.addEventListener("keydown",e=>{
    if(e.isComposing || e.keyCode===229 || e.repeat)return;
    if(e.key==="Enter"){e.preventDefault();nextMatch();}
    if(e.key==="Escape")dismiss();
});
bar.querySelector("button").onclick=nextMatch;
bar.lastElementChild.onclick=dismiss;
bridge.postMessage({v:1,kind:"ready"});
