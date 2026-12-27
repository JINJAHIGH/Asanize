    // Runs in the same trusted document as the template buttons. Observe the UI only:
    // never send a comment, change task state or intercept the page's keyboard handling.
    const sendControls = 'button,[role="button"]';
    const reduced = matchMedia('(prefers-reduced-motion: reduce)');
    const effects = new Set(), decorated = new Map();
    const moving = () => animations && !reduced.matches;
    let generation = 0, celebrationRun = 0;
    const iconUrl = svg => 'data:image/svg+xml,'+encodeURIComponent(
        '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 32 32">'+svg+'</svg>');
    const vehicle = iconUrl(
        '<path fill="#cb3b4f" d="M11 15Q4 16 4 27L12 23M21 15Q28 16 28 27L20 23"/>'+
        '<path fill="#ffd04c" d="M13 24Q13 29 16 32Q19 29 19 24"/>'+
        '<path fill="#fff4e9" stroke="#833644" stroke-width="1.3" d="M16 1Q6 9 11 24H21Q26 9 16 1Z"/>'+
        '<path fill="#f6514b" d="M16 1Q12 4 11 8H21Q20 4 16 1M10 20H22L21 24H11Z"/>'+
        '<circle cx="16" cy="13" r="3.6" fill="#314f70"/><circle cx="15" cy="12" r="1.4" fill="#9cf3ff"/>');

    function configureEffects(enabled,celebrate,send,count=celebrationCount) {
        if (enabled===animations && triple===celebrate && rocket===send && count===celebrationCount) return;
        animations=enabled; triple=celebrate; rocket=send; celebrationCount=count;
        resetEffects();
    }
    function resetEffects() {
        generation++;
        celebrationRun++;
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
        if (!moving() || !rocket) return;
        for (const area of document.querySelectorAll(composer)) {
            for (const button of area.querySelectorAll(sendControls)) {
                if (decorated.has(button) || button.closest('[contenteditable="true"]') ||
                    button.hasAttribute('data-petal-comment')) continue;
                const label = [button.ariaLabel,button.title,button.textContent].map(t=>(t||'').trim());
                if (!label.some(t=>/^(?:送信|コメント(?:する|を送信)?|send(?: comment)?|comment|post comment)(?:$|\s*[(（])/i.test(t)) &&
                    !button.matches('[class*="submitButton" i],[class*="sendButton" i]')) continue;
                if (!commentTarget(button)) continue;
                const original=button.querySelector('svg,img');
                const mark=document.createElement('img');
                mark.alt=''; mark.src=vehicle; mark.dataset.petalRocket='';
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
        el.dataset.petalEffect='';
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

    // Coordinates in the supplied 1588 x 994 sprite sheet. The corner exclusions
    // keep the neighbouring character out of each frame. The last polygon marks
    // the moving part, followed by its joint, angular range and half-period.
    const creatures=[
        {name:'phoenix',box:[998,172,546,390],cut:[0,0,62,45],scale:.95,lane:-.065,delay:0,
            part:'M1038 214 L1315 210 L1421 266 L1395 312 C1340 324 1300 382 1194 369 L1037 347 Z',joint:[1395,288],swing:7,beat:315},
        {name:'narwhal',box:[832,574,522,395],cut:[0,0,88,143],scale:1,lane:.05,delay:.1,
            part:'M831 902 L948 869 L966 966 L838 968 Z',joint:[925,889],swing:11,beat:270},
        {name:'otter',box:[351,503,523,319],cut:[0,0,170,132],scale:.79,lane:.245,delay:.13,
            part:'M369 756 L549 755 L616 822 L373 821 Z',joint:[555,792],swing:9,beat:350},
        {name:'yeti',box:[570,44,478,350],scale:.9,lane:-.28,delay:.31,
            part:'M909 140 L1042 85 L1044 211 L895 233 Z',joint:[918,181],swing:11,beat:240},
        {name:'unicorn',box:[35,169,522,522],cut:[258,455,264,67],scale:.82,lane:.025,delay:.51,
            part:'M40 428 L221 426 L244 465 L208 609 L39 622 Z',joint:[232,462],swing:8,beat:360}
    ];
    let drawings, awaitingSheet;
    function clippedSprite(sheet,creature) {
        const [x,y,w,h]=creature.box;
        const body=document.createElement('canvas');
        body.width=w; body.height=h;
        const ctx=body.getContext('2d',{willReadFrequently:true});
        ctx.drawImage(sheet,x,y,w,h,0,0,w,h);
        if (creature.cut) ctx.clearRect(...creature.cut);
        // Remove the white matte from the antialiased outer pixels. Keep the
        // grain and colour of the interior intact, even on Asana's dark theme.
        const pixels=ctx.getImageData(0,0,w,h), rgba=pixels.data;
        const tint=new Uint8Array(w*h);
        for (let i=0;i<rgba.length;i+=4)
            tint[i/4]=rgba[i+3] ? 255-Math.min(rgba[i],rgba[i+1],rgba[i+2]) : 0;
        for (let n=0;n<tint.length;n++) {
            const i=n*4;
            if (tint[n]<12) {rgba[i+3]=0; continue;}
            // At an edge estimate the unmatted colour from its darker neighbour.
            const low=Math.min(tint[n-2],tint[n+2],tint[n-2*w],tint[n+2*w]);
            const full=low<18 ? Math.max(65,tint[n-2],tint[n+2],tint[n-2*w],tint[n+2*w]) : 65;
            if (tint[n]>=full) continue;
            const alpha=tint[n]/full;
            for (let k=i;k<i+3;k++) rgba[k]=255-(255-rgba[k])/alpha;
            rgba[i+3]*=alpha;
        }
        ctx.putImageData(pixels,0,0);
        const limb=body.cloneNode();
        const arm=limb.getContext('2d');
        const outline=new Path2D(creature.part);
        arm.translate(-x,-y);
        arm.clip(outline);
        arm.drawImage(body,x,y);
        // Overlap the hinge slightly so rotation cannot open a seam.
        ctx.translate(-x,-y);
        ctx.globalCompositeOperation='destination-out';
        ctx.fill(outline);
        ctx.globalCompositeOperation='source-over';
        ctx.clip(outline);
        ctx.beginPath();
        ctx.arc(...creature.joint,58,0,2*Math.PI);
        ctx.clip();
        ctx.drawImage(limb,x,y);
        return {body,limb};
    }
    async function loadCelebrations(source) {
        const request=awaitingSheet;
        if (!request || drawings) return;
        try {
            const sheet=new Image();
            sheet.src=source;
            await sheet.decode();
            if (sheet.naturalWidth!==1588 || sheet.naturalHeight!==994) return;
            drawings=creatures.map(c=>clippedSprite(sheet,c));
            if (request.token===generation && request.url===location.href && moving() && triple) playCelebration();
        } catch { /* An unavailable sheet should never interrupt completion. */ }
        finally { awaitingSheet=null; }
    }

    function rainbow(shadow,delay,duration,angle,name) {
        const bands=['#ff595f','#ff9954','#ffe96c','#60e8a0','#55caff','#b395ff'];
        const paths=bands.map((color,i)=>{
            const y=9+i*6;
            return '<path fill="'+color+'" d="M0 '+y+' C55 '+(y+25)+' 108 '+(13+i*4)+' 180 '+(23+i*2.1)+
                ' v2.6 C108 '+(17.5+i*4)+' 55 '+(y+31.5)+' 0 '+(y+6.5)+' Z"/>';
        });
        const arc=new DOMParser().parseFromString('<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 180 60">'+
            paths.join('')+'</svg>','image/svg+xml').documentElement;
        arc.style.cssText='position:absolute;width:172%;height:auto;transform-origin:right center;'+
            'mask-image:linear-gradient(90deg,transparent,#000 45%,#000 88%,transparent);filter:blur(2.5px);opacity:.94';
        arc.style.right=(name==='phoenix'?39:49)+'%';
        arc.style.top=(name==='otter'||name==='unicorn'?31:24)+'%';
        shadow.append(arc);
        arc.animate([-3,3].map(skew=>({transform:'rotate('+angle+'deg) skewY('+skew+'deg)'})),
            {duration:420,delay,iterations:Math.ceil(duration/420),direction:'alternate',fill:'both',easing:'ease-in-out'});
        for (let i=0;i<6;i++) {
            const star=document.createElement('span');
            const size=(i%2?3:5)+'%';
            Object.assign(star.style,{position:'absolute',left:'33%',top:(49+(i*7)%19)+'%',width:size,height:size,
                opacity:0,background:'#fffde3',
                clipPath:'polygon(50% 0,63% 37%,100% 50%,63% 63%,50% 100%,37% 63%,0 50%,37% 37%)'});
            shadow.append(star);
            const travel=(i%2?4600:2900);
            star.animate([{opacity:0,transform:'rotate('+angle+'deg) translateX(0) scale(.3)'},
                {opacity:1,offset:.42},{opacity:0,transform:'rotate('+angle+'deg) translateX(-'+travel+'%) scale(1.2)'}],
                {duration:640,delay:delay+i*106,iterations:Math.ceil(duration/640)});
        }
    }

    function playCelebration() {
        // A new completion replaces the previous sequence without interrupting the rocket.
        for (const item of effects) if (item.dataset.petalCelebration) item.getAnimations()[0]?.cancel();
        playWave(celebrationCount,++celebrationRun,location.href);
    }

    function playWave(remaining,run,url) {
        const w=innerWidth,h=innerHeight,angle=-Math.atan2(h,w)*180/Math.PI;
        const duration=Math.min(2900,Math.max(1950,Math.hypot(w,h)/(w>1200 ? .84 : .62)));
        const size=Math.min(305,w*.16,h*.32);
        // Each creature owns one pair of canvases. Reuse them only after the whole wave exits.
        const wave=creatures.slice(0,remaining);
        let inFlight=wave.length;
        wave.forEach((c,index)=>{
            const width=size*c.scale,delay=c.delay*duration+(index===4 && w<800?480:0);
            const flight=index===4?duration*1.15:duration;
            const el=sprite(0,0,width);
            el.dataset.petalCelebration=c.name;
            el.style.background='none';
            const shadow=el.attachShadow({mode:'open'});
            rainbow(shadow,delay,flight,angle,c.name);
            const {body,limb}=drawings[index];
            const [x,y,bw,bh]=c.box;
            for (const layer of [body,limb]) {
                layer.style.cssText='position:absolute;width:100%;height:auto;left:0;top:'+(50-50*bh/bw)+'%';
                shadow.append(layer);
            }
            limb.style.transformOrigin=(c.joint[0]-x)/bw*100+'% '+(c.joint[1]-y)/bh*100+'%';
            limb.getAnimations().forEach(a=>a.cancel());
            limb.animate([-c.swing,c.swing].map(a=>({transform:'rotate('+a+'deg)'})),
                {duration:c.beat,delay,iterations:Math.ceil(flight/c.beat),direction:'alternate',easing:'ease-in-out'});
            // Follow the screen diagonal, easing through the centre. The fifth
            // character trails behind the group, especially on narrow windows.
            const frames=[];
            for (let i=0;i<=48;i++) {
                const t=i/48, p=t*2-1;
                const progress=.5+.31*p+(p<0 ? .42 : .58)*p*p*p;
                const x=w*progress, y=h*(1+c.lane-progress);
                const tilt=2.2*Math.sin(t*4*Math.PI+index);
                frames.push({transform:'translate3d('+x+'px,'+y+'px,0) rotate('+tilt+'deg)'});
            }
            const motion=fly(el,frames,flight,delay);
            if (remaining>wave.length) motion.addEventListener('finish',()=>{
                if (--inFlight===0 && run===celebrationRun && url===location.href)
                    playWave(remaining-wave.length,run,url);
            });
        });
    }

    function celebrateTask() {
        if (drawings) { playCelebration(); return; }
        awaitingSheet={token:generation,url:location.href};
        window.chrome.webview.postMessage('petal.celebrations');
    }

    // Delay the effect until the editor clears or the completion control changes state.
    function whenChanged(check,run) {
        const token=generation;
        let tries=0;
        function verify() {
            if (token!==generation) return;
            if (check()) run();
            else if (++tries<24) setTimeout(verify,65);
        }
        setTimeout(verify,0);
    }
    const sending=new WeakSet(), completing=new WeakSet();
    function observeSend(button) {
        const info=decorated.get(button);
        const editor=info && commentTarget(button)?.editor;
        if (!editor || sending.has(editor) || !contents(editor).trim()) return;
        sending.add(editor);
        setTimeout(()=>sending.delete(editor),350);
        const rect=info.mark.getBoundingClientRect();
        whenChanged(()=>!editor.isConnected || !contents(editor).trim(),
            ()=>launch(info,rect.left+rect.width/2,rect.top+rect.height/2));
    }
    document.addEventListener('click',e=>{
        if (!moving()) return;
        const button=e.target.closest('button,[role="button"],[role="checkbox"],[class*="CompletionStatus"]');
        if (!button || button.disabled || button.ariaDisabled==='true') return;
        if (rocket && decorated.has(button)) observeSend(button);
        if (!triple || completing.has(button)) return;
        const label=el=>[el.ariaLabel,el.title,el.textContent].join(' ').trim();
        const completion='[class*="CompletionStatus"],[class*="CompletionButton"],[data-testid*="completion"]';
        if (!/完了にする|完了としてマーク|mark (?:as )?complete|\bcomplete task\b/i.test(label(button)) &&
            !button.matches(completion)) return;
        const done=el=>el.ariaChecked==='true' || el.getAttribute('aria-pressed')==='true' ||
            /未完了に|完了を取り消|incomplete|mark (?:as )?not complete/i.test(label(el)) ||
            /^(完了|completed)$/i.test(label(el)) || /--completed\b|--isComplete\b/i.test(el.className);
        if (done(button)) return;
        const page=location.href, parent=button.parentElement;
        completing.add(button);
        setTimeout(()=>completing.delete(button),1600);
        // A rerender or navigation alone is not confirmation of completion.
        whenChanged(()=>{
            if (page!==location.href) return false;
            if (button.isConnected) return done(button);
            if (!parent?.isConnected) return false;
            const replacements=parent.querySelectorAll(completion);
            return replacements.length===1 && done(replacements[0]);
        },()=>{
            completing.delete(button);
            celebrateTask();
        });
    },true);
    document.addEventListener('keydown',e=>{
        if (!moving() || !rocket || e.isComposing || e.key!=='Enter' || e.shiftKey) return;
        for (const [button] of decorated)
            if (commentTarget(button)?.editor.contains(e.target)) { observeSend(button); break; }
    },true);
