// Synchronous WebView2 fixture called from FeatureTests on the local test page.
(() => {
    'use strict';
    if (location.origin!=='https://tests.asanize.invalid') return 'isolated page required';
    const configure=window.__asanizeGuards;
    const fixture=document.createElement('section');
    const dialog=()=>document.querySelector('dialog[data-asanize-guard][open]');
    function answer(yes) { dialog().querySelectorAll('button')[yes?1:0].click(); }
    function assert(ok,message) { if (!ok) throw new Error(message); }
    const key=(el,name,init={})=>el.dispatchEvent(new KeyboardEvent('keydown',{key:name,bubbles:true,cancelable:true,...init}));
    const edit=(el,inputType='insertText')=>el.dispatchEvent(new InputEvent('beforeinput',{inputType,data:'A',bubbles:true,cancelable:true}));
    try {
        assert(configure,'guards not installed');
        fixture.innerHTML=
            '<div class="SpreadsheetTaskRow"><button aria-label="完了にする" style="display:inline-flex"><span></span></button></div>'+
            '<div class="CommentComposer"><textarea>draft</textarea><button aria-label="コメント (Ctrl+Enter)"></button></div>'+
            '<div role="menuitem">タスクを削除</div><button>タスクを作成</button>'+
            '<div class="CollaboratorToken"><button aria-label="削除"></button></div>'+
            '<div role="dialog"><h2>共有</h2><button>招待</button></div>'+
            '<div class="CopilotInputObjectiveCard-container"><textarea>prompt</textarea><button>送信</button></div>'+
            '<div class="CommentStory"><button>削除</button></div>'+
            '<div class="TaskPane"><div class="TaskPaneTitle"><textarea>Original</textarea></div>'+
            '<button aria-label="タスクを完了にする"></button><div class="SubtaskRow"><button class="TaskCompletionButton"></button></div></div>'+
            '<button aria-label="未完了にする"></button><button>削除</button><button>送信</button><button>招待</button>'+
            '<div class="QuickAddTask"><textarea aria-label="タスク名">New</textarea></div>'+
            '<button><svg aria-label="Mark as complete (Ctrl+Enter)"><path/></svg></button>'+
            '<button><span class="TaskCompletionStatus"></span></button>'+
            '<button aria-label="完了としてマーク"></button><button aria-label="未完了としてマーク"></button>';
        document.body.append(fixture);
        const buttons=fixture.querySelectorAll('button,[role="menuitem"]');
        const actions=['confirmComplete','confirmComment','confirmDeleteTask','confirmCreateTask',
            'confirmRemoveMember','confirmInvite','confirmDash','confirmDeleteComment'];
        const all=Object.fromEntries([...actions,'confirmRename'].map(k=>[k,true]));
        for (const [i,action] of actions.entries()) {
            const btn=buttons[i];
            let clicks=0;
            btn.onclick=()=>clicks++;
            configure({...all,[action]:false});
            btn.click();
            assert(!dialog() && clicks===1,action+' independent off');
            configure({[action]:true});
            configure({[action]:true});
            (btn.firstElementChild || btn).click();
            assert(dialog()?.dataset.asanizeGuard===action && clicks===1,action+' intercepted');
            assert(document.activeElement.textContent==='キャンセル',action+' safe default focus');
            answer(false);
            assert(!dialog() && clicks===1,action+' cancel');
            btn.click();
            answer(true);
            assert(!dialog() && clicks===2,action+' continue once');
        }
        configure(all);
        for (const btn of [...buttons].slice(10,14).concat(buttons[17])) {
            btn.click();
            assert(!dialog(),'unrelated action or undo intercepted');
        }
        for (const btn of [...buttons].slice(14,17)) {
            let calls=0;
            btn.onclick=()=>calls++;
            (btn.querySelector('path,span') || btn).dispatchEvent(new MouseEvent('click',{bubbles:true,cancelable:true}));
            assert(!calls && dialog()?.dataset.asanizeGuard==='confirmComplete','completion icon');
            answer(true);
            assert(calls===1 && !dialog(),'completion click resumed');
        }
        const [comment,dash,title,newTitle]=fixture.querySelectorAll('textarea');
        newTitle.focus();
        assert(edit(newTitle) && !dialog(),'rename prompt in new-task form');
        key(newTitle,'Enter');
        assert(dialog()?.dataset.asanizeGuard==='confirmCreateTask','quick create keyboard');
        answer(false);
        const empty=title.cloneNode();
        empty.value='';
        title.after(empty);
        empty.focus();
        assert(edit(empty),'first letter of new title');
        empty.value='A';
        assert(edit(empty) && !dialog(),'second letter of new title');
        empty.remove();
        const picker=document.createElement('div');
        picker.className='DueDatePicker';
        picker.innerHTML='<button role="gridcell">12</button><button>クリア</button>';
        fixture.append(picker);
        configure({...all,confirmDueUpdate:true,confirmDueClear:true});
        for (const [index,action] of ['confirmDueUpdate','confirmDueClear'].entries()) {
            picker.children[index].click();
            assert(dialog()?.dataset.asanizeGuard===action && dialog().querySelector('select').length===4,action);
            answer(false);
        }
        picker.children[0].click();
        dialog().querySelector('select').value='hour';
        answer(true);
        picker.children[0].click();
        assert(!dialog(),'one hour suppression');
        configure({...all,confirmDueUpdate:true,until:{confirmDueUpdate:Date.now()-100}});
        picker.children[0].click();
        assert(dialog(),'expired one hour suppression');
        dialog().querySelector('select').value='session';
        answer(true);
        picker.children[0].click();
        assert(!dialog(),'session suppression');
        title.dataset.taskId='12345';
        title.focus();
        assert(!dialog() && key(title,'Enter') && edit(title,'insertLineBreak') && !dialog(),'focus or enter intercepted');
        title.setSelectionRange(1,2);
        assert(!edit(title) && dialog()?.dataset.asanizeGuard==='confirmRename','rename prompt');
        answer(false);
        assert(!dialog() && title.value==='Original','cancel title edit');
        title.focus();
        title.setSelectionRange(1,2);
        edit(title);
        answer(true);
        assert(document.activeElement===title && title.value==='OAiginal' && edit(title) && !dialog(),'confirm title edit');
        title.blur();
        title.focus();
        title.dispatchEvent(new CompositionEvent('compositionstart',{bubbles:true,cancelable:true}));
        assert(!dialog(),'task already allowed');
        title.dataset.taskId='67890';
        edit(title);
        assert(dialog()?.dataset.asanizeGuard==='confirmRename','IME start in new title edit session');
        key(document.activeElement,'Escape');
        assert(!dialog() && title.value==='OAiginal','escape');
        for (const [target,action] of [[comment,'confirmComment'],[dash,'confirmDash'],[fixture.firstElementChild,'confirmComplete']]) {
            let calls=0;
            target.onkeydown=()=>calls++;
            key(target,'Enter',{ctrlKey:true});
            assert(dialog()?.dataset.asanizeGuard===action && !calls,action+' keyboard');
            answer(true);
            assert(!dialog() && calls===1,action+' keyboard resume');
        }
        key(dash,'Enter',{isComposing:true});
        key(dash,'Enter',{shiftKey:true});
        key(comment,'Enter');
        key(comment,'Enter',{shiftKey:true});
        key(buttons[1],'Delete');
        assert(edit(comment,'insertParagraph') && !dialog(),'IME, delete or newline intercepted');
        let sent=0;
        buttons[1].onclick=()=>sent++;
        comment.onkeydown=()=>buttons[1].click();
        key(comment,'Enter',{ctrlKey:true});
        answer(true);
        assert(sent===1 && !dialog(),'duplicate confirmation in comment composer');
        const form=document.createElement('form');
        form.className='ShareDialog';
        form.innerHTML='<button type="submit">招待</button>';
        form.onsubmit=e=>{e.preventDefault();sent++;};
        fixture.append(form);
        form.requestSubmit();
        assert(dialog()?.dataset.asanizeGuard==='confirmInvite' && sent===1,'form submit intercepted');
        answer(true);
        assert(sent===2 && !dialog(),'form submit resumed once');
        form.remove();
        buttons[3].click();
        dialog().remove();
        buttons[3].click();
        assert(dialog()?.dataset.asanizeGuard==='confirmCreateTask','removed dialog blocked page');
        answer(false);
        let deleted=false;
        buttons[2].onclick=()=>deleted=true;
        buttons[2].click();
        buttons[2].remove();
        answer(true);
        assert(!deleted,'stale target replayed');
        const cell=document.createElement('div');
        cell.className='SpreadsheetCell SpreadsheetGridTaskNameAndDetailsCellGroup SpreadsheetTaskRow-nameOrDetailsCell';
        cell.style.cssText='display:flex;width:340px;padding-left:24px';
        cell.innerHTML='<span style="flex:none">7</span>'+
            '<div class="SpreadsheetGridTaskNameAndDetailsCellGroup-additionalTaskButtonsContainer" style="flex:none;width:30px"></div>'+
            '<svg class="TaskCompletionStatusIndicator" style="width:16px;height:16px;flex:none"></svg>'+
            '<label class="SpreadsheetTaskName" style="flex:0 auto;min-width:1px;overflow:hidden;white-space:nowrap">'+
                '長いタスク名'.repeat(15)+'</label><button style="flex:none">詳細</button>';
        fixture.append(cell);
        const [number,slot,icon,name,details]=cell.children;
        const start=name.offsetWidth, numberLeft=number.offsetLeft, detailsLeft=details.offsetLeft;
        const paneCell=cell.cloneNode(true);
        fixture.querySelector('.TaskPane').append(paneCell);
        configure({detailCompletionOnly:true});
        assert(buttons[0].style.display==='none' && buttons[10].style.display==='none','list controls visible');
        assert([...buttons].slice(14).every(btn=>btn.style.display==='none'),'list icon variant visible');
        assert(!buttons[8].style.display && !buttons[9].style.display,'task pane or subtask hidden');
        assert(!icon.getClientRects().length && name.offsetWidth===start+46 && slot.offsetWidth===0 &&
            number.offsetLeft===numberLeft && details.offsetLeft===detailsLeft,'task name did not fill the empty list slot');
        assert(paneCell.querySelector('label').offsetWidth===start,'task pane layout changed');
        slot.append(document.createElement('button'));
        assert(slot.offsetWidth===30 && name.offsetWidth===start+16,'subtask controls lost their space');
        slot.replaceChildren();
        assert(name.offsetWidth===start+46,'recycled list row kept an empty slot');
        configure({});
        assert(name.offsetWidth===start && !cell.querySelector('[data-asanize-hidden-completion]'),'list spacing not restored');
        assert(buttons[0].style.display==='inline-flex' && !buttons[10].style.display,'display not restored');
        return 'ok';
    } catch (error) {
        return 'guard failure: '+error.message;
    } finally {
        if (configure) configure({});
        fixture.remove();
    }
})();
