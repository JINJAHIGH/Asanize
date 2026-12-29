    // Runs in the same trusted document as the template buttons. Observe the UI only:
    // never send a comment or intercept the page's keyboard handling.
    const sendControls = 'button,[role="button"]';
    const reduced = matchMedia('(prefers-reduced-motion: reduce)');
    const effects = new Set(), decorated = new Map(), flights = new Set();
    const moving = () => animations && rocket && !reduced.matches;
    let generation = 0;
    const iconUrl = svg => 'data:image/svg+xml,'+encodeURIComponent(
        '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 32 32">'+svg+'</svg>');
    const vehicle = iconUrl(
        '<path fill="#cb3b4f" d="M11 15Q4 16 4 27L12 23M21 15Q28 16 28 27L20 23"/>'+
        '<path fill="#ffd04c" d="M13 24Q13 29 16 32Q19 29 19 24"/>'+
        '<path fill="#fff4e9" stroke="#833644" stroke-width="1.3" d="M16 1Q6 9 11 24H21Q26 9 16 1Z"/>'+
        '<path fill="#f6514b" d="M16 1Q12 4 11 8H21Q20 4 16 1M10 20H22L21 24H11Z"/>'+
        '<circle cx="16" cy="13" r="3.6" fill="#314f70"/><circle cx="15" cy="12" r="1.4" fill="#9cf3ff"/>');

    function configureEffects(enabled,send) {
        if (enabled===animations && rocket===send) return;
        animations=enabled; rocket=send;
        resetEffects();
    }
    function resetEffects() {
        generation++;
        flights.clear();
        for (const item of effects) item.remove();
        effects.clear();
        for (const [button,info] of decorated) restoreSend(button,info);
        decorateSendButtons();
    }
    reduced.addEventListener('change',resetEffects);
    function restoreSend(button,info) {
        info.mark.remove();
        if (info.original) info.original.style.visibility=info.visibility;
        decorated.delete(button);
    }
    // Sending can replace the button or editor before the rocket comes back.
    // Keep each flight attached to its composer, not to a particular image.
    function sendTarget(button) {
        const target=commentTarget(button);
        if (!target) return null;
        const root=target.card.closest('.CommentComposer,.CommentComposerV2,.CommentOnlyComposer') || target.card;
        return {...target,root,parent:root.parentElement,previous:root.previousElementSibling,path:location.pathname};
    }
    function sameComposer(flight,info) {
        if (flight.editor===info.editor || flight.card===info.card) return true;
        if (flight.path!==info.path || flight.card.isConnected) return false;
        return flight.root===info.root ||
            (!flight.root.isConnected && flight.parent===info.parent && flight.previous===info.previous);
    }
    function syncRocket(info) {
        const away=[...flights].some(flight=>sameComposer(flight,info));
        info.mark.style.opacity=away?'0':'';
        info.mark.style.visibility=away?'hidden':'';
    }
    function decorateSendButtons() {
        for (const [button,info] of decorated) {
            if (!button.isConnected || info.mark.parentNode!==button ||
                (info.original && !button.contains(info.original))) restoreSend(button,info);
        }
        if (!moving()) return;
        for (const area of document.querySelectorAll(composer)) {
            for (const button of area.querySelectorAll(sendControls)) {
                if (decorated.has(button) || button.closest('[contenteditable="true"]') ||
                    button.hasAttribute('data-asanize-comment')) continue;
                const label = [button.ariaLabel,button.title,button.textContent].map(t=>(t||'').trim());
                if (!label.some(t=>/^(?:送信|コメント(?:する|を送信)?|send(?: comment)?|comment|post comment)(?:$|\s*[(（])/i.test(t)) &&
                    !button.matches('[class*="submitButton" i],[class*="sendButton" i]')) continue;
                const target=sendTarget(button);
                if (!target) continue;
                button.querySelectorAll('[data-asanize-rocket]').forEach(old=>old.remove());
                const original=button.querySelector('svg,img');
                const mark=document.createElement('img');
                mark.alt=''; mark.src=vehicle; mark.dataset.asanizeRocket='';
                mark.style.cssText='pointer-events:none;width:20px;height:20px;vertical-align:middle;flex:none';
                if (original) {
                    const slot=original.getBoundingClientRect();
                    mark.style.width=mark.style.height=Math.max(16,slot.width||20)+'px';
                    mark.style.marginRight=-(slot.width||20)+'px';
                }
                const info={...target,mark,original,visibility:original?.style.visibility};
                syncRocket(info);
                if (original) original.style.visibility='hidden';
                button.prepend(mark);
                decorated.set(button,info);
            }
        }
    }
    function sprite(x,y,size,kind) {
        const el=document.createElement('span');
        el.dataset.asanizeEffect=kind;
        el.setAttribute('aria-hidden','true');
        Object.assign(el.style,{position:'fixed',left:(x-size/2)+'px',top:(y-size/2)+'px',
            width:size+'px',height:size+'px',pointerEvents:'none',zIndex:'2147483646',
            background:kind==='smoke'?'#b4c5d4':'url("'+vehicle+'") center / contain no-repeat',borderRadius:'50%'});
        document.body.append(el);
        effects.add(el);
        return el;
    }
    function fly(el,frames,duration,delay=0) {
        const motion=el.animate(frames,{duration,delay,fill:'both'});
        const remove=()=>{effects.delete(el);el.remove();};
        motion.onfinish=motion.oncancel=remove;
        return motion;
    }
    function smoke(x,y,delay,takeoff=false) {
        const count=takeoff?32:14;
        for (let i=0;i<count;i++) {
            const dx=(i%2?1:-1)*(10+Math.random()*(takeoff?62:35));
            const dy=5+Math.random()*(takeoff?37:19);
            const puff=sprite(x,y,11+Math.random()*(takeoff?15:9),'smoke');
            if (takeoff) puff.style.background=i%3?'#bacbd9':'#e2ebf2';
            fly(puff,[
                {opacity:0,transform:'scale(.2)'},
                {opacity:.65,offset:.15},
                {opacity:0,transform:'translate('+dx+'px,'+(-dy)+'px) scale(1.6)'}
            ],takeoff?720:500,delay+i*(takeoff?10:15));
        }
    }
    let previousDirection;
    function takeoffPath(x,y) {
        const rise=y+50;
        const left=Math.max(0,Math.min(rise*.85,x-24));
        const right=Math.max(0,Math.min(rise*.85,innerWidth-x-24));
        const choices=[-3,-2,-1,0,1,2,3].filter(n=>n!==previousDirection &&
            (n===0 || (n<0?left:right)>=45));
        const direction=choices[Math.floor(Math.random()*choices.length)] ?? 0;
        previousDirection=direction;
        const dx=(direction<0?left:right)*direction/3;
        const tilt=Math.atan2(dx,rise);
        // Lift off upright, then bank toward a point above the viewport.
        return [
            {transform:'translate(0,0) rotate(0) scale(.86)',easing:'cubic-bezier(.42,0,.75,.45)'},
            {transform:`translate(${dx*.04}px,${-rise*.1}px) rotate(${tilt*.65}rad) scale(1.08)`,
                offset:.34,easing:'cubic-bezier(.42,.12,.76,.5)'},
            {transform:`translate(${dx}px,${-rise}px) rotate(${tilt}rad) scale(1.45)`}
        ];
    }
    function launch(target,x,y) {
        const token=generation;
        flights.add(target);
        for (const info of decorated.values()) if (sameComposer(target,info)) syncRocket(info);
        smoke(x,y+10,0,true);
        fly(sprite(x,y,24,'launch'),takeoffPath(x,y),650);
        setTimeout(()=>{
            if (token!==generation) return;
            const current=[...decorated.values()].find(info=>sameComposer(target,info) && info.mark.isConnected);
            const rect=current?.mark.getBoundingClientRect();
            if (rect?.width) { x=rect.left+rect.width/2; y=rect.top+rect.height/2; }
            smoke(x,y+10,650);
            const landing=fly(sprite(x,y,24,'landing'),[
                {transform:'translateY(-'+(y+50)+'px) scale(1.45)',easing:'cubic-bezier(.17,.5,.18,1)'},
                {transform:'translate(-10px,-42px) rotate(11deg) scale(1.2)',offset:.58},
                {transform:'translate(5px,-18px) rotate(-8deg)',offset:.78},
                {transform:'translate(-1px,-5px) rotate(3deg)',offset:.91},
                {transform:'translate(0,0) rotate(0) scale(.85)'}
            ],1120);
            function landed() {
                if (!flights.delete(target)) return;
                for (const info of decorated.values()) syncRocket(info);
            }
            landing.addEventListener('finish',landed);
            landing.addEventListener('cancel',landed);
        },3000);
    }

    const sending=new WeakSet();
    function observeSend(button) {
        const info=decorated.get(button);
        const target=info && sendTarget(button);
        const editor=target?.editor;
        if (!editor || sending.has(editor) || !contents(editor).trim()) return;
        sending.add(editor);
        setTimeout(()=>sending.delete(editor),350);
        const rect=info.mark.getBoundingClientRect();
        // Wait for the draft to clear before launching the rocket.
        const token=generation;
        let tries=0;
        function verify() {
            if (token!==generation) return;
            if (!editor.isConnected || !contents(editor).trim())
                launch(target,rect.left+rect.width/2,rect.top+rect.height/2);
            else if (++tries<24) setTimeout(verify,65);
        }
        setTimeout(verify,0);
    }
    document.addEventListener('click',e=>{
        if (!moving()) return;
        const button=e.target.closest(sendControls);
        if (decorated.has(button) && !button.disabled && button.ariaDisabled!=='true') observeSend(button);
    },true);
    document.addEventListener('keydown',e=>{
        if (!moving() || e.isComposing || e.key!=='Enter' || e.shiftKey) return;
        for (const [button] of decorated)
            if (commentTarget(button)?.editor.contains(e.target)) { observeSend(button); break; }
    },true);
