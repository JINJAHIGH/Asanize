((showComments,showDash,animations,triple,rocket,celebrationCount) => {
    'use strict';
    if (window.top !== window || location.origin !== '__ORIGIN__' || !window.chrome?.webview) return;
    /*__GUARDS__*/
    window.__petalGuards(__GUARD_OPTIONS__);
    const key = '__petalPageTools';
    if (window[key]) {
        window[key].setTemplateIcons(showComments,showDash);
        window[key].configureEffects(animations,triple,rocket,celebrationCount);
        return;
    }

    let pending = null, last = '', timer;
    const appMark = '__ICON__';
    const cards = '.CopilotInputObjectiveCard-container';
    const editors = '.CopilotInputObjectiveCard-input [contenteditable="true"],.CopilotInputObjectiveCard-input textarea';
    function visible(el) { return el?.isConnected && !el.closest('details:not([open])') && el.getClientRects().length > 0; }
    function taskName(root=document) {
        const el = [...root.querySelectorAll('.TaskPaneTitle textarea, textarea[aria-label="タスク名"], textarea[aria-label="Task name"], .TaskPaneTitle [contenteditable="true"]')]
            .find(node=>visible(node) && (root!==document || node.closest('.TaskPane')));
        if (!el || (root===document && document.activeElement === el)) return '';
        return (el.value || el.innerText || '').trim().slice(0, 512);
    }
    function expand(text,card) {
        const pane=card.closest('.TaskPane') || card.closest('[role="dialog"]') || card;
        const assignee=pane.querySelector('.TaskPaneAssignee .AssigneeToken-name,.TaskPaneAssignee .Token-name,[data-testid="task-assignee-name"]') ||
            pane.querySelector('.TaskPaneAssignee [class*="AssigneeToken"],.TaskPaneAssignee [class*="UserToken"],.TaskPaneAssignee .Avatar');
        const today=new Date(), next=new Date(today);
        do { next.setDate(next.getDate()+1); } while (next.getDay()===0 || next.getDay()===6);
        const format=d=>[d.getFullYear(),d.getMonth()+1,d.getDate()].map(n=>String(n).padStart(2,'0')).join('/');
        const values={
            今日:format(today), 翌営業日:format(next), タスク名:taskName(pane),
            担当者:visible(assignee) ? (assignee.innerText || assignee.getAttribute('aria-label') || assignee.title || '').trim() : '',
            タスクURL:/^\/(?:1\/\d+\/(?:[^/]+\/)*(?:task|item)\/\d+|0\/\d+\/\d+)(?:\/|$)/.test(location.pathname) ?
                location.origin+location.pathname : ''
        };
        let missing='';
        const result=text.replace(/\{\{(今日|翌営業日|タスク名|担当者|タスクURL)\}\}/g,(_,name)=>{
            if (!values[name] && !missing) missing=name;
            return values[name];
        });
        return missing ? {missing} : result;
    }
    const contents = el => el instanceof HTMLTextAreaElement ? el.value : el.innerText;
    const commentEditors='[contenteditable="true"],textarea';
    const composer='.CommentComposer,.CommentComposerV2,.CommentOnlyComposer,[class*="CommentComposer-"],[class*="CommentOnlyComposer-"],[class*="CommentInput"],[class*="CommentEditor"]';
    function commentTarget(anchor) {
        // Search outwards only to the nearest editor group. Never fall through to
        // another comment, task title, task description or Dash input.
        for (let card=anchor.parentElement, i=0; card && i<9; card=card.parentElement,i++) {
            if (card.matches('.TaskPane,body,main,[role="dialog"],'+cards)) break;
            const inputs=[...card.querySelectorAll(commentEditors)].filter(el=>visible(el) &&
                !el.closest('.TaskPaneTitle,.TaskPaneDescription,'+cards));
            if (inputs.length>1) return null;
            const editor=inputs[0];
            if (editor && (card.matches(composer) || anchor.closest(composer) || editor.closest(composer) ||
                /コメント|comment/i.test([editor.getAttribute('aria-label'),editor.getAttribute('data-placeholder'),editor.placeholder].join(' ')) ||
                editor.matches('.ProseMirror,[role="textbox"]')))
                return {card,editor};
        }
        return null;
    }
    // Leave a repeat press to the click handler. Only the host knows if the
    // native menu is still open (it may already have closed via Escape).
    function dismissTemplateMenu(event) {
        if (event && pending?.button.contains(event.target)) return;
        window.removeEventListener('pointerdown',dismissTemplateMenu,true);
        pending = null;
        window.chrome.webview.postMessage('petal.dismissTemplateMenu');
    }
    function begin(button,comments,signal) {
        if (pending && pending.button !== button) dismissTemplateMenu();
        const target=comments ? commentTarget(button) : null;
        const card = comments ? target?.card : button.closest(cards);
        const editor = comments ? target?.editor : card?.querySelector(editors);
        if (!visible(editor)) return;
        const s = window.getSelection();
        const range = s.rangeCount && editor.contains(s.anchorNode) && editor.contains(s.focusNode) ? s.getRangeAt(0).cloneRange() : null;
        pending = { button, editor, card, range, comments, url: location.href, text: contents(editor), start: editor.selectionStart, end: editor.selectionEnd };
        if (signal === 'petal.comments' || signal === 'petal.templates')
            window.removeEventListener('pointerdown',dismissTemplateMenu,true);
        else
            window.addEventListener('pointerdown',dismissTemplateMenu,true);
        window.chrome.webview.postMessage(signal);
    }
    function decorate(card) {
        const at = card.querySelector('.CopilotInputObjectiveCard-inputActions .AtMentionIcon')?.closest('button,[role="button"]') ||
            card.querySelector('.CopilotInputObjectiveCard-inputActions [aria-label="@メンション"], .CopilotInputObjectiveCard-inputActions [aria-label*="@mention" i]');
        if (!at || !card.querySelector(editors)) return;
        const old = card.querySelector('[data-petal-dash]');
        if (old && old.previousElementSibling === at) return;
        if (old) old.remove();
        addButton(at,false);
    }
    function addButton(at,comments) {
        const btn = document.createElement('button');
        btn.type = 'button';
        if (comments) btn.dataset.petalComment='templates';
        else btn.dataset.petalDash='templates';
        const label = comments ? 'コメント定型文' : 'Dashテンプレート';
        btn.title = label+'（Ctrl+クリックで一覧、右クリックでメニュー）';
        btn.setAttribute('aria-label',label);
        btn.setAttribute('aria-haspopup','menu');
        const size = comments ? Math.max(24,Math.min(32,at.offsetHeight)) : at.offsetWidth || 28;
        const glyph = comments ? 17 : Math.round(at.querySelector('svg')?.getBoundingClientRect().width || 16);
        Object.assign(btn.style,{display:'inline-flex',flex:'0 0 auto',alignItems:'center',justifyContent:'center',
            width:size+'px',height:(at.offsetHeight || size)+'px',border:'none',borderRadius:'6px',padding:'0',
            cursor:'pointer',backgroundColor:'transparent',boxSizing:'border-box'});
        const mark = document.createElement('img');
        mark.alt = ''; mark.width = glyph; mark.height = glyph; mark.src = appMark;
        btn.append(mark);
        btn.onmouseenter = () => btn.style.backgroundColor = 'rgba(127,127,145,.15)';
        btn.onmouseleave = () => btn.style.backgroundColor = 'transparent';
        btn.onmousedown = e => e.preventDefault();
        function invoke(e,signal) {
            e.preventDefault();
            e.stopPropagation();
            if (e.isTrusted || location.origin==='https://tests.petal.invalid') begin(btn,comments,signal);
        }
        const quick = comments ? 'petal.quick' : 'petal.dashQuick';
        const full = comments ? 'petal.comments' : 'petal.templates';
        btn.addEventListener('click', e=>invoke(e,e.ctrlKey ? full : quick));
        btn.addEventListener('contextmenu', e=>invoke(e,comments?'petal.commentMenu':'petal.dashMenu'));
        at.insertAdjacentElement('afterend',btn);
    }
    function setTemplateIcons(comments,dash) {
        showComments=comments;
        showDash=dash;
        if (!comments) document.querySelectorAll('[data-petal-comment]').forEach(btn=>btn.remove());
        if (!dash) document.querySelectorAll('[data-petal-dash]').forEach(btn=>btn.remove());
        refresh();
    }
    function decorateComments() {
        if (!showComments) return;
        const keep=new Set();
        const candidates=document.querySelectorAll('[aria-label*="感謝"],[title*="感謝"],[aria-label*="appreciat" i],[title*="appreciat" i],'+
            '[aria-label*="kudos" i],[class*="Appreciation"],[class*="Celebration"],[class*="Composer"] button,[class*="Composer"] [role="button"]');
        for (const el of candidates) {
            const at=el.closest('button,[role="button"]') || el.querySelector('button,[role="button"]') ||
                (el.matches('[tabindex],[class*="AppreciationButton"]') ? el : null);
            if (!visible(at) || at.closest('[contenteditable="true"]') || at.dataset.petalComment) continue;
            const label=[el.getAttribute('aria-label'),el.title,at.getAttribute('aria-label'),at.title,at.textContent,el.getAttribute('class')].join(' ');
            if (!/感謝|appreciat|kudos/i.test(label) || !commentTarget(at)) continue;
            if (!at.nextElementSibling?.hasAttribute('data-petal-comment')) addButton(at,true);
            keep.add(at.nextElementSibling);
        }
        document.querySelectorAll('[data-petal-comment]').forEach(btn=>{ if (!keep.has(btn)) btn.remove(); });
    }
    const settingsDialogs='[role="dialog"],dialog,.Modal,.UserSettingsDialog,.UserSettingsModal';
    function dialogClose(dialog) {
        // Don't act on a nested dialog, a tab's own controls, or a form's submit button.
        const candidates=[...dialog.querySelectorAll('button,[role="button"]')].filter(el=>
            el.closest(settingsDialogs)===dialog && visible(el) &&
            !el.closest('[role="tabpanel"],[role="tablist"],[role="menu"],[contenteditable="true"]') &&
            !el.matches(':disabled,[aria-disabled="true"]') && !(el.form && el.type==='submit') &&
            (el.matches('.Modal-closeButton,.ModalHeader-closeButton,.DialogHeader-closeButton') ||
                /^(設定を閉じる|close settings)$/i.test(el.ariaLabel || el.title || '') ||
                (/^(閉じる|close)$/i.test(el.ariaLabel || el.title || '') &&
                    (el.parentElement===dialog || el.closest('header,[class*="ModalHeader"],[class*="DialogHeader"]')))));
        return candidates.length===1 ? candidates[0] : null;
    }
    let openingSettings=false;
    function openPageSettings(button,account) {
        if (openingSettings || !visible(button)) return;
        openingSettings=true;
        const surface=button.closest(account?'[role="menu"],.AbstractMenu,.Menu,.UserMenu,.AccountMenu,.ProfileMenu,.Popover':
            settingsDialogs) || button.parentElement;
        const close=account ? null : dialogClose(surface);
        if (close) close.click();
        else button.dispatchEvent(new KeyboardEvent('keydown',{
            key:'Escape',code:'Escape',keyCode:27,which:27,bubbles:true,cancelable:true
        }));
        // Wait for Asana's dismissal animation, then allow the underlying page to paint
        // before the host captures the backdrop. Never retry Escape on a different layer.
        const deadline=performance.now()+600;
        function afterDismiss() {
            if (visible(surface) && getComputedStyle(surface).visibility!=='hidden' && performance.now()<deadline)
                return requestAnimationFrame(afterDismiss);
            requestAnimationFrame(()=>{
                openingSettings=false;
                window.chrome.webview.postMessage('petal.settings');
            });
        }
        requestAnimationFrame(afterDismiss);
    }
    function settingsButton(row,kind) {
        const button=document.createElement('button');
        button.type='button';
        button.dataset.petalSettings=kind;
        button.setAttribute('aria-haspopup','dialog');
        const account=kind==='account', style=getComputedStyle(row);
        Object.assign(button.style,{
            display:'flex',alignItems:'center',flex:'none',boxSizing:'border-box',
            width:'100%',height:(row.offsetHeight || (account?32:28))+'px',
            marginBlock:style.marginBlock,padding:account?'0 24px':'0 8px',gap:'12px',
            border:'none',borderRadius:account?'0':'8px',cursor:'pointer',whiteSpace:'nowrap',
            fontFamily:style.fontFamily,fontSize:style.fontSize,fontWeight:style.fontWeight,
            color:row.ariaSelected==='true'?'inherit':style.color,backgroundColor:'transparent'
        });
        if (account) {
            if (row.closest('[role="menu"]')) button.setAttribute('role','menuitem');
            const mark=document.createElement('img');
            mark.alt=''; mark.width=mark.height=16; mark.src=appMark;
            button.append(mark);
        }
        button.append('Petal 設定');
        button.onmouseenter=()=>button.style.backgroundColor='rgba(127,127,145,.15)';
        button.onmouseleave=()=>button.style.backgroundColor='transparent';
        // Prevent Asana's own selection handler from activating a neighbouring row.
        button.onpointerdown=button.onmousedown=e=>e.stopPropagation();
        button.onkeydown=e=>{ if (e.key==='Enter' || e.key===' ') e.stopPropagation(); };
        button.onclick=e=>{
            e.preventDefault();
            e.stopPropagation();
            if (e.isTrusted || location.origin==='https://tests.petal.invalid')
                openPageSettings(button,account);
        };
        row.insertAdjacentElement('afterend',button);
        return button;
    }
    function labelPetalNotifications(button) {
        const scope=settingsDialogs+',.ModalContent';
        const dialog=button.closest(scope);
        if (!dialog || !dialog.textContent.includes('ブラウザー')) return;
        const selected=button.parentElement.querySelector('[role="tab"][aria-selected="true"]');
        if (selected && (selected.textContent.trim() || selected.ariaLabel)!=='通知') return;
        // Only change Asana's two labels. Preserve controls and their event handlers.
        const nodes=document.createTreeWalker(dialog,NodeFilter.SHOW_TEXT);
        while (nodes.nextNode()) {
            const node=nodes.currentNode, text=node.data.trim();
            if (text!=='ブラウザー通知' && !/^ブラウザーで受信する通知のタイプをカスタマイズできます。?$/.test(text)) continue;
            const parent=node.parentElement;
            if (parent.closest(scope)!==dialog || !visible(parent) ||
                parent.closest('[contenteditable],textarea,[role="textbox"],.TaskPane')) continue;
            node.data=node.data.replace('ブラウザー','Petal');
        }
    }
    function decorateSettings() {
        // Match the neighbouring rows too. A project menu or a task can also say "設定".
        const keep=new Set();
        const label=node=>(node.textContent.trim() || node.getAttribute('aria-label') || '').trim();
        const surfaces='[role="menu"],[role="tablist"],[role="dialog"],.AbstractMenu,.Menu,.Modal,'+
            '.UserMenu,.AccountMenu,.ProfileMenu,.UserSettingsDialog,.UserSettingsModal,'+
            '.Popover,.ModalContent,[class*="UserSettings-"],[class*="SettingsDialog-"]';
        const areas=new Set(document.querySelectorAll(surfaces));
        // Some popovers only give a role to the interactive items, not the container.
        for (const item of document.querySelectorAll('[role="menuitem"],[role="tab"],.MenuItem,.BaseMenuItem,.MenuItemBase,.VerticalTab'))
            if (!item.closest(surfaces) && /^(設定|ハック|settings|hacks)$/i.test(label(item)))
                areas.add(item.parentElement);
        for (const area of areas) {
            if (area.parentElement?.closest(surfaces)) continue;
            if (!/設定|ハック|settings|hacks/i.test(area.textContent) &&
                !area.querySelector('[aria-label="設定"],[aria-label="ハック"],[aria-label="settings" i],[aria-label="hacks" i]')) continue;
            for (let row of area.querySelectorAll('button,a,li,div,span,[role],[tabindex]')) {
                const text=label(row);
                const kind=/^(設定|settings)$/i.test(text)?'account':/^(ハック|hacks)$/i.test(text)?'hacks':null;
                if (!kind || row.closest('[contenteditable="true"]') || !visible(row)) continue;
                // Asana may wrap the interactive row in a list item or place its label inside a span.
                while (row.parentElement!==area && label(row.parentElement)===text) row=row.parentElement;
                const peers=kind==='account'?
                    /^(プロフィール|別のアカウントを追加|ログアウト|(?:my )?profile|add another account|log out)$/i:
                    /^(連携|パーソナライズ|メール転送|プロフィール|apps|integrations|personalization|email forwarding|profile)$/i;
                if (![...row.parentElement.children].some(sibling=>peers.test(label(sibling)))) continue;
                const next=row.nextElementSibling;
                keep.add(next?.dataset.petalSettings===kind?next:settingsButton(row,kind));
            }
        }
        for (const button of keep)
            if (button.dataset.petalSettings==='hacks') labelPetalNotifications(button);
        document.querySelectorAll('[data-petal-settings]').forEach(btn=>{ if (!keep.has(btn)) btn.remove(); });
    }
    /*__EFFECTS__*/
    function inspect() {
        timer = undefined;
        decorateSettings();
        if (showDash) document.querySelectorAll(cards).forEach(decorate);
        decorateComments();
        decorateSendButtons();
        const state = location.pathname + '|' + taskName();
        if (state !== last) { last = state; window.chrome.webview.postMessage('petal.task'); }
    }
    function refresh() { if (timer === undefined) timer = setTimeout(inspect, 140); }
    function hasTarget(comments) {
        return pending?.comments===comments && pending.url===location.href && visible(pending.editor) &&
            pending.card.contains(pending.editor) && pending.editor.matches(comments?commentEditors:editors) &&
            contents(pending.editor)===pending.text;
    }
    function insert(text,comments) {
        const p = pending;
        if (!hasTarget(comments)) return false;
        if (comments) {
            text=expand(text,p.card);
            if (text.missing) return text.missing;
        }
        window.removeEventListener('pointerdown',dismissTemplateMenu,true);
        const el = p.editor;
        el.focus();
        const plain = el instanceof HTMLTextAreaElement;
        const sel = getSelection();
        function restore(range,start,end) {
            if (plain) return el.setSelectionRange(start,end);
            if (!range || !el.contains(range.commonAncestorContainer)) {
                range = document.createRange();
                range.selectNodeContents(el);
                range.collapse(false);
            }
            sel.removeAllRanges();
            sel.addRange(range);
        }
        restore(p.range,p.start,p.end);
        // Rich editors such as ProseMirror own their paste transaction and history.
        if (!plain) {
            const transfer = new DataTransfer();
            transfer.setData('text/plain',text);
            const paste = new ClipboardEvent('paste',{clipboardData:transfer,bubbles:true,cancelable:true});
            if (!el.dispatchEvent(paste) || contents(el)!==p.text) {
                if (contents(el)===p.text) return false;
                pending = null;
                return true;
            }
        }
        // Chromium coalesces insertText with adjacent typing. A selection command
        // closes that typing group. Restore the selection synchronously on both sides.
        if (document.activeElement!==el) return false;
        document.execCommand('selectAll');
        restore(p.range,p.start,p.end);
        document.execCommand('insertText',false,text);
        if (contents(el)===p.text) return false;
        if (document.activeElement===el) {
            const after = !plain && sel.rangeCount ? sel.getRangeAt(0).cloneRange() : null;
            const start = el.selectionStart, end = el.selectionEnd;
            document.execCommand('selectAll');
            restore(after,start,end);
        }
        pending = null;
        return true;
    }
    const api = {refresh,taskName,insert,hasTarget,setTemplateIcons,configureEffects,loadCelebrations};
    Object.defineProperty(window,key,{value:api});
    new MutationObserver(refresh).observe(document.documentElement,{childList:true,subtree:true});
    document.addEventListener('focusin',refresh,true);
    document.addEventListener('focusout',refresh,true);
    document.addEventListener('change',refresh,true);
    window.addEventListener('popstate',refresh);
    inspect();
})(__SHOW_COMMENTS__,__SHOW_DASH__,__ANIMATIONS__,__TRIPLE__,__ROCKET__,__CELEBRATION_COUNT__);
