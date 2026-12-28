// Synthetic account menu and settings dialog for the local WebView2 fixture only.
(() => {
    if (location.origin!=='https://tests.asanize.invalid') return;
    const fixture=document.createElement('div');
    fixture.innerHTML=`
        <div role="menu"><button>プロジェクトの詳細</button><button>設定</button></div>
        <div role="dialog"><button>ハック</button><button aria-label="閉じる">キャンセル</button>
            <span class="unchanged">ブラウザー通知</span>
        </div>
        <div role="menu" id="asanizeAccountMenu">
            <div role="menuitem">プロフィール</div>
            <div id="accountRow" role="menuitem"><svg width="16" height="16"></svg><span>設定</span></div>
            <div role="menuitem">別のアカウントを追加</div>
        </div>
        <div role="dialog" id="asanizeAsanaSettings">
            <header><h2>設定</h2><button type="button" aria-label="閉じる">×</button></header>
            <div role="tablist">
                <div><button role="tab">プロフィール</button></div>
                <div><button role="tab" aria-selected="true">通知</button></div>
                <div><button role="tab">連携</button></div>
                <div id="hacksRow"><button role="tab"><span>ハック</span></button></div>
            </div>
            <div role="tabpanel"><button aria-label="閉じる">×</button>
                <button id="notifications"><svg width="16" height="16"></svg>ブラウザー通知</button>
                <p>ブラウザーで受信する通知のタイプをカスタマイズできます</p>
                <div contenteditable="true"><span class="unchanged">ブラウザー通知</span></div>
            </div>
            <div role="dialog"><button aria-label="閉じる">×</button><span class="unchanged">ブラウザー通知</span></div>
        </div>`;
    document.body.append(fixture);
    const account=fixture.querySelector('#asanizeAccountMenu');
    const hacks=fixture.querySelector('#asanizeAsanaSettings');
    const notifications=hacks.querySelector('#notifications');
    const icon=notifications.firstChild;
    const close=hacks.querySelector('header button');
    let wrong=false, escaped=0, dismissed=0;
    fixture.addEventListener('click',event=>{
        if (event.target!==close && !event.target.closest('[data-asanize-settings]')) wrong=true;
    },true);
    account.onkeydown=event=>{
        if (event.key!=='Escape' || !event.target.matches('[data-asanize-settings="account"]')) return;
        event.preventDefault();
        event.stopPropagation();
        escaped++;
        setTimeout(()=>account.remove(),60);
    };
    close.onclick=()=>{
        dismissed++;
        setTimeout(()=>hacks.remove(),60);
    };
    let redrawn=false;
    window.asanizeMenus={
        get account() { return fixture.querySelector('#accountRow + [data-asanize-settings="account"]'); },
        get hacks() { return fixture.querySelector('#hacksRow + [data-asanize-settings="hacks"]'); },
        labels() {
            return notifications.textContent==='Asanize通知' && notifications.firstChild===icon &&
                hacks.querySelector('p').textContent==='Asanizeで受信する通知のタイプをカスタマイズできます' &&
                [...fixture.querySelectorAll('.unchanged')].every(el=>el.textContent==='ブラウザー通知');
        },
        ready() {
            if (fixture.querySelectorAll('[data-asanize-settings]').length!==2 ||
                ![this.account,this.hacks].every(btn=>btn?.type==='button' && btn.textContent==='Asanize 設定' &&
                    btn.getAttribute('aria-haspopup')==='dialog') ||
                !this.account.querySelector('img[src^="data:image/png;base64,"]')?.naturalWidth) return false;
            if (!redrawn) {
                // A rerender must restore the label and leave exactly one working button.
                if (!this.labels()) return false;
                redrawn=true;
                notifications.lastChild.replaceWith('ブラウザー通知');
                const row=fixture.querySelector('#accountRow');
                row.after(row.cloneNode(true));
                row.remove();
                this.hacks.remove();
                return false;
            }
            return true;
        },
        closed(kind) {
            if (wrong || account.isConnected || escaped!==1) return false;
            return kind==='account' ? hacks.isConnected && dismissed===0 : !hacks.isConnected && dismissed===1;
        },
        dispose() { fixture.remove(); delete window.asanizeMenus; }
    };
})();
