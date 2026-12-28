    // Runs in the same trusted document as the template buttons. Observe the UI only:
    // never send a comment or intercept the page's keyboard handling.
    const sendControls = 'button,[role="button"]';
    const reduced = matchMedia('(prefers-reduced-motion: reduce)');
    const effects = new Set(), decorated = new Map();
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
                if (!commentTarget(button)) continue;
                const original=button.querySelector('svg,img');
                const mark=document.createElement('img');
                mark.alt=''; mark.src=vehicle; mark.dataset.asanizeRocket='';
                mark.style.cssText='pointer-events:none;width:20px;height:20px;vertical-align:middle;flex:none';
                if (original) {
                    const slot=original.getBoundingClientRect();
                    mark.style.width=mark.style.height=Math.max(16,slot.width||20)+'px';
                    mark.style.marginRight=-(slot.width||20)+'px';
                }
                const info={mark,original,visibility:original?.style.visibility};
                if (original) original.style.visibility='hidden';
                button.prepend(mark);
                decorated.set(button,info);
            }
        }
    }
    function sprite(x,y,size,image) {
        const el=document.createElement('span');
        el.dataset.asanizeEffect='';
        el.setAttribute('aria-hidden','true');
        Object.assign(el.style,{position:'fixed',left:(x-size/2)+'px',top:(y-size/2)+'px',
            width:size+'px',height:size+'px',pointerEvents:'none',zIndex:'2147483646',
            background:image?'url("'+image+'") center / contain no-repeat':'#b4c5d4',borderRadius:'50%'});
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
    function smoke(x,y,delay) {
        for (let i=0;i<14;i++) {
            const dx=(i%2?1:-1)*(10+Math.random()*35);
            fly(sprite(x,y,11+Math.random()*9),[
                {opacity:0,transform:'scale(.2)'},
                {opacity:.65,offset:.15},
                {opacity:0,transform:'translate('+dx+'px,'+(-5-Math.random()*19)+'px) scale(1.6)'}
            ],500,delay+i*15);
        }
    }
    function launch(info,x,y) {
        const token=generation;
        const mark=info.mark;
        mark.style.opacity='0';
        const top='translateY(-'+(y+50)+'px) scale(1.45)';
        smoke(x,y+10,0);
        fly(sprite(x,y,24,vehicle),[
            {transform:'scale(.86)',easing:'cubic-bezier(.64,0,.8,.4)'},
            {transform:top}
        ],650);
        setTimeout(()=>{
            if (token!==generation) return;
            const rect=mark.getBoundingClientRect();
            if (rect.width) { x=rect.left+rect.width/2; y=rect.top+rect.height/2; }
            smoke(x,y+10,650);
            const landing=fly(sprite(x,y,24,vehicle),[
                {transform:'translateY(-'+(y+50)+'px) scale(1.45)',easing:'cubic-bezier(.17,.5,.18,1)'},
                {transform:'translate(-10px,-42px) rotate(11deg) scale(1.2)',offset:.58},
                {transform:'translate(5px,-18px) rotate(-8deg)',offset:.78},
                {transform:'translate(-1px,-5px) rotate(3deg)',offset:.91},
                {transform:'translate(0,0) rotate(0) scale(.85)'}
            ],1120);
            landing.addEventListener('finish',()=>mark.style.opacity='');
        },3000);
    }

    const sending=new WeakSet();
    function observeSend(button) {
        const info=decorated.get(button);
        const editor=info && commentTarget(button)?.editor;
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
                launch(info,rect.left+rect.width/2,rect.top+rect.height/2);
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
