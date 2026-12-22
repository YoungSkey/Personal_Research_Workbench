// Coordinates are in PDF units. Test full segments so a fast pointer cannot skip a thin stroke.
function distance2([x,y],[a,b],[c,d]){
    const dx=c-a,dy=d-b;
    const t=Math.min(1,Math.max(0,((x-a)*dx+(y-b)*dy)/(dx*dx+dy*dy||1)));
    return (x-a-t*dx)**2+(y-b-t*dy)**2;
}
function side([x,y],[a,b],[c,d]){
    return (a-x)*(d-y)-(b-y)*(c-x);
}
function touches(a,b,c,d,r){
    if(Math.min(a[0],b[0])>Math.max(c[0],d[0])+r ||
       Math.max(a[0],b[0])+r<Math.min(c[0],d[0]) ||
       Math.min(a[1],b[1])>Math.max(c[1],d[1])+r ||
       Math.max(a[1],b[1])+r<Math.min(c[1],d[1]))return false;
    if(side(a,b,c)*side(a,b,d)<0 && side(c,d,a)*side(c,d,b)<0)return true;
    return Math.min(distance2(a,c,d),distance2(b,c,d),distance2(c,a,b),distance2(d,a,b))<=r*r;
}
export function hitStroke(ink,from,to,radius){
    let a=[ink[0].X,ink[0].Y];
    for(let i=1;i<ink.length;i++){
        const p=ink[i];
        const b=[p.X,p.Y];
        if(touches(from,to,a,b,radius))return true;
        a=b;
    }
    return false;
}

export function createBookmarkEditor(post){
    const panel=document.querySelector("#bookmark-editor");
    const body=panel.querySelector("textarea"),save=panel.querySelector(".save");
    const cancel=panel.querySelector(".cancel"),error=panel.querySelector("output");
    const excerpt=panel.querySelector("blockquote");
    let draft,request=0;
    function close(){
        panel.close();
        draft=null;
        body.value=excerpt.textContent="";
    }
    function position(x,y){
        panel.style.left=Math.max(8,Math.min(x+12,innerWidth-panel.offsetWidth-12))+"px";
        panel.style.top=Math.max(8,Math.min(y+14,innerHeight-panel.offsetHeight-12))+"px";
    }
    function open(host,anchor,quote,existing){
        const v=host.viewport,b=host.getBoundingClientRect();
        const [x,y]=v.convertToViewportPoint(anchor.Left,anchor.Top);
        draft={page:host.number,geometry:{Version:1,Bookmark:true,Boxes:[anchor],Bounds:host.bounds},
            mark:existing?.id||"",revision:existing?.revision||0,quote};
        panel.querySelector("strong").textContent=(existing?"编辑书签":"添加书签")+"  ·  第 "+host.number+" 页";
        excerpt.textContent=quote;
        excerpt.hidden=!quote;
        body.value=existing?.content||"";
        save.disabled=!body.value.trim();
        cancel.disabled=body.readOnly=false;
        error.textContent="";
        panel.showModal();
        position(b.left+x,b.top+y);
        body.focus();
    }
    cancel.onclick=close;
    panel.oncancel=e=>{e.preventDefault();if(!body.readOnly)close();};
    body.oninput=()=>{save.disabled=!body.value.trim();};
    panel.onkeydown=e=>{
        e.stopPropagation();
        if(!e.isComposing && e.ctrlKey && e.key==="Enter"){e.preventDefault();save.click();}
    };
    save.onclick=()=>{
        if(!draft || body.readOnly || !body.value.trim())return;
        save.disabled=cancel.disabled=body.readOnly=true;
        error.textContent="正在保存…";
        draft.request=++request;
        post("bookmark",{...draft,comment:body.value});
    };
    function result(message){
        if(!draft || message.request!==draft.request)return;
        if(message.ok){close();return;}
        save.disabled=cancel.disabled=body.readOnly=false;
        error.textContent="未保存，请检查当前书签后重试。";
        body.focus();
    }
    addEventListener("resize",()=>{if(panel.open)position(panel.offsetLeft-12,panel.offsetTop-14);});
    return {open,close,result,get visible(){return panel.open;}};
}
