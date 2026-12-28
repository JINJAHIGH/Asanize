// Included after the top-level document and origin checks in features.js.
// Keep confirmation in this tab. No form contents or task names go to the host.
(() => {
    if (window.__asanizeGuards) return;
    const questions = {
        confirmComplete: 'タスクを完了にしますか？',
        confirmComment: 'コメントを投稿しますか？',
        confirmDeleteTask: 'タスクを削除しますか？',
        confirmCreateTask: 'タスクを作成しますか？',
        confirmRemoveMember: 'メンバーまたはコラボレーターを削除しますか？',
        confirmDueUpdate: '期日を更新しますか？',
        confirmDueClear: '期日をクリアしますか？',
        confirmRename: 'タスク名を編集しますか？',
        confirmInvite: '招待を送信しますか？',
        confirmDash: 'Dash に送信しますか？',
        confirmDeleteComment: 'コメントを削除しますか？'
    };
    const pane = '.TaskPane,.TaskPaneHeader,.TaskPaneSubtasks,.TaskDetailsPane,[data-testid="task-pane"],[data-testid="task-details"]';
    const row = '.TaskRow,.SpreadsheetTaskRow,.BoardCard,.SubtaskRow,[class*="TaskNameCell"],[data-testid="task-row"]';
    const newTask = '[class*="QuickAdd"],[class*="CreateTask"],[class*="TaskCreate"],[class*="NewTask"],[data-testid="create-task"]';
    const title = '.TaskPaneTitle,[class*="TaskNameCell"],[class*="TaskRow-name"],[aria-label="タスク名"],[aria-label="Task name" i]';
    const editor = 'textarea,input,[contenteditable="true"]';
    const comment = '[class*="CommentComposer"],[class*="CommentOnlyComposer"],[class*="CommentInput"],[class*="CommentEditor"],[class*="ReplyComposer"]';
    const dash = '[class*="CopilotInput"],[class*="DashInput"],[class*="DashComposer"]';
    const share = '[class*="ShareDialog"],[class*="SharingDialog"],[class*="ShareModal"],[class*="ShareMenu"],[data-testid*="share-dialog"]';
    const completion = '[class*="CompletionStatus"],[class*="CompletionButton"],[class*="TaskCompletionToggle"],[class*="TaskCompletionCheckbox"],[data-testid*="task-completion"]';
    const duePicker='[class*="DueDatePicker"],[class*="DueDatePopover"],[data-testid*="due-date-picker"],[aria-label="期日"],[aria-label="Due date" i]';
    const day='[role="gridcell"],[class*="CalendarDay"],[data-date]';
    const clickable = 'button,[role="button"],[role="menuitem"],.MenuItem,[role="checkbox"],input[type="submit"],input[type="checkbox"]';
    const control = clickable+','+completion;
    const unavailable = ':disabled,[aria-disabled="true"],[data-asanize-comment],[data-asanize-dash],[data-asanize-settings]';

    function ownIcon(el,selector) {
        // A task card can itself have role=button and contain another clickable control.
        const icon=el.querySelector(selector);
        return icon?.closest(clickable)===el ? icon : null;
    }
    function labels(el) {
        const icon=ownIcon(el,'[title],[aria-label]');
        return [el.getAttribute('aria-label'),el.title,el.getAttribute('data-tooltip'),el.textContent,el.getAttribute('value'),
            icon?.getAttribute('aria-label'),icon?.getAttribute('title')]
            .filter(s=>s && s.length<160)
            .map(s=>s.trim().replace(/\s*(?:[(（]|(?:Tab|Ctrl)\s*[+-]).*$/i,'').trim());
    }
    const has = (names,re) => names.some(name=>re.test(name));
    function isCompleteControl(el,names) {
        if (el.matches(row)) return false;
        if (el.closest(completion)) return true;
        if (el.querySelector(clickable)) return false;
        return ownIcon(el,completion) ||
            has(names,/完了にする|完了(?:済み)?としてマーク|完了を取り消す|^(?:(?:サブ)?タスクを)?未?完了(?:済み)?に?する$|\bmark (?:task )?(?:as )?(?:incomplete|not complete|complete)\b|\bcomplete task\b/i) ||
            (has(names,/^(?:完了|完了済み|completed)$/i) && el.closest(row+','+pane));
    }
    function isDone(el,names) {
        const done='[aria-checked="true"],[aria-pressed="true"],[class*="--completed"],[class*="--isComplete"]';
        return el.matches(done) || el.closest(completion)?.matches(done) || ownIcon(el,done) ||
            has(names,/未完了に|未完了として|完了を取り消|incomplete|not complete|^(?:完了|完了済み|completed)$/i);
    }
    function inShare(el) {
        if (el.closest(share)) return true;
        const dialog=el.closest('[role="dialog"],dialog');
        return dialog && /共有|share/i.test([dialog.ariaLabel,dialog.querySelector('h1,h2,[role="heading"]')?.textContent].join(' '));
    }
    function buttonAction(el) {
        if (!el || el.closest(unavailable)) return;
        const names=labels(el);
        const due=el.closest(duePicker);
        if (has(names,/^(?:期日を?(?:クリア|削除|解除)|(?:clear|remove) due date)$/i) ||
            (due && has(names,/^(?:クリア|削除|clear|remove date)$/i))) return 'confirmDueClear';
        if (has(names,/^(?:期日を?(?:更新|保存|設定)|(?:update|save|set) due date)$/i) ||
            (due && (el.closest(day) || has(names,/^(?:今日|明日|来週|保存|適用|today|tomorrow|next week|save|apply)$/i)))) return 'confirmDueUpdate';
        if (isCompleteControl(el,names)) return isDone(el,names) ? null : 'confirmComplete';
        if (has(names,/^(?:コメントを?削除(?:する)?|delete comment)$/i)) return 'confirmDeleteComment';
        if (has(names,/^(?:(?:サブ)?タスクを?削除(?:する)?|delete (?:sub)?tasks?)$/i)) return 'confirmDeleteTask';
        if (has(names,/(?:メンバー|コラボレーター).*(?:削除|外す)|remove (?:.* )?(?:member|collaborator)/i) ||
            (has(names,/を削除$|^remove /i) && el.closest('[class*="MemberRow"],[class*="Collaborator"]'))) return 'confirmRemoveMember';
        // A plain "Delete" can refer to a file, project, rule, etc. Require context.
        if (has(names,/^(?:削除(?:する)?|外す|取り除く|delete|remove|[×✕])$/i)) {
            const menu=el.closest('[role="menu"],[role="dialog"],dialog,.Menu')?.textContent || '';
            if (el.closest('[class*="CommentStory"],[class*="CommentMenu"],[class*="CommentActions"],[class*="DeleteComment"]') ||
                /コメントを編集|コメントへのリンク|edit comment|copy comment link/i.test(menu)) return 'confirmDeleteComment';
            if (el.closest('[class*="MemberRow"],[class*="MemberList"],[class*="Collaborator"],[class*="RemoveMember"]')) return 'confirmRemoveMember';
            if (el.closest('[class*="TaskActionsMenu"],[class*="TaskMenu"],[class*="DeleteTask"]') ||
                /タスクを複製|タスクを削除|duplicate task|delete task/i.test(menu)) return 'confirmDeleteTask';
        }
        if (has(names,/^(?:(?:サブ)?タスクを?(?:追加|作成)(?:する)?|(?:add|create) (?:a )?(?:new )?(?:sub)?task)$/i) ||
            (el.closest(newTask) && has(names,/^(?:作成|追加|create|add)$/i))) return 'confirmCreateTask';
        if (has(names,/^(?:招待(?:する|を送信)?|invite|send invites?)$/i) && inShare(el)) return 'confirmInvite';
        const send=has(names,/^(?:送信(?:する)?|send|submit)$/i) ||
            el.matches('[class*="submitButton" i],[class*="sendButton" i],input[type="submit"]');
        if (has(names,/^Dash\s*に送信$|^send to dash$/i) || (send && el.closest(dash))) return 'confirmDash';
        if (has(names,/^コメント(?:する|を(?:投稿|送信))$|^(?:send|post) comment$/i) ||
            ((send || has(names,/^(?:コメント|投稿|comment|post)$/i)) && el.closest(comment))) return 'confirmComment';
    }

    // Asana recycles rows and moves controls between panes. Only touch changed
    // subtrees and retain inline layout values so switching off restores them.
    const hidden = new Map();
    // The list reserves a separate slot before the completion icon. Return it
    // to the name only while empty, even when Asana recycles a row in place.
    const compactNames=document.createElement('style');
    compactNames.textContent=`
        .SpreadsheetGridTaskNameAndDetailsCellGroup:has(> [data-asanize-hidden-completion])
        > .SpreadsheetGridTaskNameAndDetailsCellGroup-additionalTaskButtonsContainer:empty {
            display:none !important;
        }`;
    function restore(el) {
        const old=hidden.get(el);
        if (!old) return;
        if (el.style.display==='none') el.style.setProperty('display',...old);
        el.removeAttribute('data-asanize-hidden-completion');
        hidden.delete(el);
    }
    function inspect(el) {
        if (el.matches(control) && !el.closest(pane) && isCompleteControl(el,labels(el))) {
            if (hidden.has(el)) return;
            hidden.set(el,[el.style.display,el.style.getPropertyPriority('display')]);
            el.style.setProperty('display','none','important');
            el.setAttribute('data-asanize-hidden-completion','');
        } else restore(el);
    }
    function scan(root) {
        if (root instanceof Element) inspect(root);
        root.querySelectorAll(control).forEach(inspect);
    }
    const observer=new MutationObserver(records=>{
        const changed=new Set();
        let removed=false;
        for (const r of records) {
            if (r.type==='attributes') {
                changed.add(r.target);
                const parent=r.target.closest(clickable);
                if (parent) changed.add(parent);
            }
            else {
                if (r.removedNodes.length) removed=true;
                const parent=r.target.closest(control);
                if (parent) changed.add(parent);
                for (const node of r.addedNodes) if (node instanceof Element) changed.add(node);
            }
        }
        if (removed) for (const el of hidden.keys()) if (!el.isConnected) restore(el);
        for (const root of changed) if (root.isConnected) scan(root);
    });
    function limitCompletion(enabled) {
        observer.disconnect();
        if (!enabled) {
            compactNames.remove();
            for (const el of hidden.keys()) restore(el);
            return;
        }
        document.head.append(compactNames);
        scan(document);
        observer.observe(document.documentElement,{childList:true,subtree:true,attributes:true,
            attributeFilter:['class','role','aria-label','title','data-tooltip','data-testid']});
    }

    let settings={}, active, replay, editing, tabHeld=false;
    const allowed=new Set();
    const anonymousTitles=new WeakMap();
    function taskKey(el) {
        const id=el.closest('[data-task-id],[data-task-gid]')?.dataset;
        const link=el.closest(row)?.querySelector('a[href*="/task/"]')?.pathname;
        const path=link || (el.closest(pane) ? location.pathname : '');
        const gid=id?.taskId || id?.taskGid || path.match(/\/task\/(\d+)/)?.[1] ||
            path.match(/^\/0\/\d+\/(\d+)(?:\/f)?\/?$/)?.[1];
        return /^[1-9]\d{0,31}$/.test(gid) ? gid : null;
    }
    function enabled(key) {
        const until=settings.until?.[key];
        return settings[key] && (until==null || (until!==0 && until<=Date.now()));
    }
    function remember(action,choice) {
        window.chrome.webview.postMessage('asanize.guard.'+action+'.'+choice);
    }
    function stop(e) { e.preventDefault(); e.stopImmediatePropagation(); }
    function ask(action,target,resume) {
        const url=location.href;
        const dialog=document.createElement('dialog');
        dialog.dataset.asanizeGuard=action;
        dialog.setAttribute('aria-label','Asanize 操作の確認');
        dialog.style.cssText='position:fixed;inset:0;margin:auto;width:340px;max-width:90vw;box-sizing:border-box;'+
            'padding:22px;border:1px solid #90909855;border-radius:14px;background:Canvas;color:CanvasText;'+
            'font:14px/1.6 "Yu Gothic UI",sans-serif;text-align:left;box-shadow:0 16px 64px #0003';
        const heading=document.createElement('strong');
        heading.textContent='Asanize　操作の確認';
        const question=document.createElement('p');
        question.textContent=questions[action];
        question.style.cssText='margin:10px 0 22px;font:inherit;color:inherit';
        const bar=document.createElement('div');
        bar.style.cssText='display:flex;justify-content:flex-end;gap:8px';
        function button(text,primary) {
            const btn=document.createElement('button');
            btn.type='button';
            btn.textContent=text;
            btn.style.cssText='padding:6px 16px;border-radius:7px;border:1px solid #90909877;cursor:pointer;font:inherit;'+
                (primary ? 'background:#285ac9;color:white' : 'background:transparent;color:inherit');
            bar.append(btn);
            return btn;
        }
        const cancel=button('キャンセル'), proceed=button('許可',true);
        cancel.autofocus=true;
        const duration=document.createElement('select');
        duration.setAttribute('aria-label','この操作の確認');
        duration.style.cssText='width:100%;font:inherit;padding:6px;margin-bottom:16px;color:inherit;background:Canvas';
        for (const [value,label] of [['once','今回のみ許可'],['hour','1時間オフにする'],
            ['session','アプリを閉じるまでオフにする'],['never','二度と表示しない']])
            duration.add(new Option(label,value));
        const state=active={dialog,cancel,proceed,finish};
        function finish(approved=false) {
            if (active!==state) return;
            active=null;
            dialog.close();
            dialog.remove();
            if (approved && target.isConnected && url===location.href && enabled(action)) {
                resume();
                if (duration.value!=='once') {
                    if (duration.value!=='never') {
                        settings.until ??= {};
                        settings.until[action]=duration.value==='hour'?Date.now()+3600000:0;
                    }
                    remember(action,duration.value);
                }
            }
        }
        dialog.addEventListener('cancel',()=>finish());
        dialog.addEventListener('close',()=>finish());
        dialog.append(heading,question,duration,bar);
        document.body.append(dialog);
        dialog.showModal();
    }

    // Titles can autosave immediately. Focus, selection and Enter are not edits.
    // Ask once per editing session, before the browser mutates the title.
    function guardTitle(e,el) {
        if (!enabled("confirmRename") || !el.matches(editor) || el.readOnly ||
            !el.closest(title) || el.closest(newTask) || ['insertLineBreak','insertParagraph'].includes(e.inputType)) return;
        const value=()=>el.value ?? el.textContent;
        const original=value();
        const gid=taskKey(el);
        if (editing?.el===el && (!editing.gid || gid===editing.gid)) return;
        if (!original.trim()) { editing={el,gid}; return; }
        if (gid ? allowed.has(gid) : anonymousTitles.get(el)===original) {
            editing={el,gid};
            return;
        }
        stop(e);
        const start=el.selectionStart, end=el.selectionEnd;
        const sel=getSelection();
        const range=sel.rangeCount && el.contains(sel.anchorNode) && el.contains(sel.focusNode) ? sel.getRangeAt(0).cloneRange() : null;
        const input=e.inputType, data=e.data ?? e.dataTransfer?.getData('text/plain');
        ask('confirmRename',el,()=>{
            if (original!==value() || el.readOnly || el.disabled) return;
            el.focus();
            if (document.activeElement!==el) return;
            editing={el,gid};
            if (gid) { allowed.add(gid); remember('confirmRename',gid); }
            else anonymousTitles.set(el,original);
            if (start!=null) el.setSelectionRange(start,end);
            else if (range && el.contains(range.commonAncestorContainer)) {
                sel.removeAllRanges();
                sel.addRange(range);
            } else return;
            // Keep the first ordinary edit in Chromium's undo history. IME
            // composition must start in the editor itself after approval.
            if ((input==='insertText' || input==='insertFromPaste') && data) document.execCommand('insertText',false,data);
            if (input==='deleteContentBackward') document.execCommand('delete');
            if (input==='deleteContentForward') document.execCommand('forwardDelete');
        });
    }
    function shortcut(e,el) {
        if (e.isComposing || e.keyCode===229 || e.altKey) return;
        if (tabHeld && e.key==='Delete') return 'confirmDeleteTask';
        if (e.key!=='Enter') return;
        const modified=e.ctrlKey || e.metaKey;
        if (el.closest(dash)) return !e.shiftKey ? 'confirmDash' : null;
        if (el.closest(comment)) {
            // Preserve ordinary newlines. Some accounts opt into Enter to post.
            const enter=el.closest(comment).querySelector('[title*="(Enter)"],[aria-label*="（Enter）"]');
            return !e.shiftKey && (modified || tabHeld || enter) ? 'confirmComment' : null;
        }
        if (el.closest(newTask) && !e.shiftKey && (modified || el.matches('input') || el.closest(title)))
            return 'confirmCreateTask';
        if (el.closest(editor) && (!modified || !el.closest(title))) return;
        if (modified && (el.closest(row+','+pane) || document.querySelector('.TaskRow--isSelected,.SpreadsheetTaskRow--isSelected')))
            return 'confirmComplete';
        if (!modified && !tabHeld && el.closest(row)) return 'confirmCreateTask';
    }
    function intercept(e) {
        const el=e.target;
        if (e.type==='blur') { if (el===window) tabHeld=false; return; }
        if (e.type==='focusout') { if (editing?.el===el) {
            if (anonymousTitles.has(el)) anonymousTitles.set(el,el.value ?? el.textContent);
            editing=null;
        } return; }
        if (!(el instanceof Element)) return;
        if (e.type==='keyup' && e.key==='Tab') tabHeld=false;
        if (active && (!active.dialog.isConnected || !active.dialog.open)) active.finish();
        if (active) {
            if (e.type==='keydown' && e.key==='Escape') { stop(e); active.finish(); return; }
            if (!active.dialog.contains(el)) { stop(e); return; }
            e.stopImmediatePropagation();
            if (e.type==='click') {
                if (el===active.cancel || el===active.dialog) active.finish();
                else if (el===active.proceed && (e.isTrusted || location.origin==='https://tests.asanize.invalid')) active.finish(true);
            }
            return;
        }
        if (e.type==='compositionstart' || e.type==='beforeinput') { guardTitle(e,el); return; }
        if (e.type==='keyup') return;
        const key=e.type==='keydown', submit=e.type==='submit';
        if (key && e.key==='Tab') {tabHeld=true;return;}
        if (key && (e.isComposing || e.keyCode===229 || !['Enter',' ','Delete'].includes(e.key))) return;
        if (!key && !submit && e.button!==0) return;
        let button;
        if (submit) {
            const candidates=el.querySelectorAll('button[type="submit"],input[type="submit"]');
            button=e.submitter || (candidates.length===1 && candidates[0]);
        } else if (!key || (e.key!=='Delete' && !el.closest(editor))) {
            button=(el.closest(duePicker) && el.closest(day)) || el.closest(clickable) || el.closest(completion);
        }
        const action=key && !button ? shortcut(e,el) : buttonAction(button);
        const target=button || el;
        if (!enabled(action) || (replay?.action===action && (replay.target===target || replay.scope?.contains(target)))) return;
        stop(e);
        // Suppress early activation handlers, then ask only on a real click/key/submit.
        if (!key && !submit && e.type!=='click') return;
        const tabShortcut=key && tabHeld && !button;
        ask(action,target,()=>{
            if (!el.isConnected || (button && buttonAction(button)!==action)) return;
            // A keyboard handler may synchronously click its own submit button.
            // Authorize that continuation only within the same local composer.
            replay={target,action,scope:key && !button ? el.closest(comment+','+dash+','+newTask) : null};
            try {
                if (submit) el.requestSubmit(e.submitter || undefined);
                else if (button) el.dispatchEvent(new MouseEvent('click',{bubbles:true,cancelable:true,
                    ctrlKey:e.ctrlKey,shiftKey:e.shiftKey,metaKey:e.metaKey,clientX:e.clientX,clientY:e.clientY}));
                else {
                    const tab=type=>el.dispatchEvent(new KeyboardEvent(type,{key:'Tab',code:'Tab',keyCode:9,bubbles:true,cancelable:true}));
                    const restoreTab=tabShortcut && !tabHeld;
                    if (restoreTab) tab('keydown');
                    el.dispatchEvent(new KeyboardEvent('keydown',e));
                    if (restoreTab) tab('keyup');
                }
            } finally { replay=null; }
        });
    }
    const events=['pointerdown','mousedown','pointerup','mouseup','click','submit','keydown','keyup','focusout','compositionstart','beforeinput','blur'];
    function configure(next) {
        if (!!next.detailCompletionOnly!==!!settings.detailCompletionOnly) limitCompletion(next.detailCompletionOnly);
        if (Object.keys(questions).some(key=>!!next[key]!==!!settings[key])) {
            active?.finish();
            editing=null;
            tabHeld=false;
            for (const name of events) window.removeEventListener(name,intercept,true);
            if (Object.keys(questions).some(key=>next[key]))
                for (const name of events) window.addEventListener(name,intercept,true);
        }
        for (const id of next.allowedTitles||[]) allowed.add(id);
        settings={...next,until:{...next.until}};
    }
    Object.defineProperty(window,'__asanizeGuards',{value:configure});
})();
