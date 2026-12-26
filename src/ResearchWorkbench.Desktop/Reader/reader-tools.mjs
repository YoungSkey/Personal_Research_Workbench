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
    const cancel=panel.querySelector(".cancel"),error=panel.querySelector("output"),color=panel.querySelector("select");
    const excerpt=panel.querySelector("blockquote");
    let draft,request=0;
    function close(notify=false){
        if(draft && notify)post("editorCancel",{request:draft.request});
        panel.close();
        draft=null;
        body.value=excerpt.textContent="";
    }
    function position(x,y){
        panel.style.left=Math.max(8,Math.min(x+12,innerWidth-panel.offsetWidth-8))+"px";
        panel.style.top=Math.max(8,Math.min(y+14,innerHeight-panel.offsetHeight-8))+"px";
    }
    function update(){
        save.disabled=!draft?.ready || !!draft.saving || (draft.bookmark && !body.value.trim());
    }
    function focus(){
        if(draft){error.textContent="请先保存或取消当前批注。";body.focus();}
    }
    function display(info,x,y){
        if(draft){focus();return false;}
        draft={...info,saving:false};
        panel.querySelector("strong").textContent=info.title+" · 第 "+info.page+" 页";
        excerpt.textContent=info.quote??"";
        excerpt.hidden=!info.quote;
        body.value=info.comment??"";
        body.placeholder=info.bookmark?"写下书签内容…":"可填写评论，也可直接保存";
        body.setAttribute("aria-label",info.bookmark?"书签内容":"批注评论");
        color.value=info.color??(info.bookmark?"Rose":"Gold");
        cancel.disabled=body.readOnly=color.disabled=false;
        error.textContent=info.ready?"":"正在核对标注位置…";
        panel.show();
        position(x,y);
        body.focus();
        update();
        return true;
    }
    function open(host,geometry,quote,action,existing){
        if(draft){focus();return;}
        const v=host.viewport,b=host.getBoundingClientRect(),anchor=geometry.Boxes[0];
        const [x,y]=v.convertToViewportPoint(anchor.Left,anchor.Top);
        const bookmark=action==="bookmark";
        const info={request:String(++request),page:host.number,quote,bookmark,
            title:existing?"编辑书签":bookmark?"添加书签":action==="area"?"区域批注":"高亮与评论",
            comment:existing?.content||"",color:existing?.color,ready:false};
        if(display(info,b.left+x,b.top+y))
            post("editorStart",{request:info.request,page:host.number,geometry,action,quote,
                mark:existing?.id||"",revision:existing?.revision||0});
    }
    function showExisting(info){
        // The host already validated the stored annotation. Its page can differ from the visible page.
        if(!display({...info,ready:true},innerWidth-360,32))post("editorCancel",{request:info.request});
    }
    function ready(message){
        if(!draft || message.request!==draft.request)return;
        draft.ready=message.ok;
        error.textContent=message.ok?"":"标注位置已变化，请取消后重试。";
        update();
    }
    cancel.onclick=()=>{if(!draft?.saving)close(true);};
    panel.oncancel=e=>{e.preventDefault();if(!draft?.saving)close(true);};
    body.oninput=update;
    panel.onkeydown=e=>{
        e.stopPropagation();
        if(!e.isComposing && e.key==="Escape"){e.preventDefault();if(!draft?.saving)close(true);}
        if(!e.isComposing && e.ctrlKey && e.key==="Enter"){e.preventDefault();save.click();}
    };
    save.onclick=()=>{
        if(!draft?.ready || draft.saving || save.disabled)return;
        draft.saving=true;
        cancel.disabled=body.readOnly=color.disabled=true;
        error.textContent="正在保存…";
        update();
        post("editorSave",{request:draft.request,comment:body.value,color:color.value});
    };
    function result(message){
        if(!draft || message.request!==draft.request)return;
        if(message.ok){close();return;}
        draft.saving=false;
        cancel.disabled=body.readOnly=color.disabled=false;
        error.textContent=message.message||"未保存，请核对标注后重试。";
        update();
        body.focus();
    }
    addEventListener("resize",()=>{if(panel.open)position(panel.offsetLeft-12,panel.offsetTop-14);});
    return {open,close,ready,result,showExisting,focus,get visible(){return panel.open;}};
}