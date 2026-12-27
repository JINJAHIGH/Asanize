// Synthetic account menu and settings dialog for the local WebView2 fixture only.
(() => {
    if (location.origin!=='https://tests.petal.invalid') return;
    const fixture=document.createElement('div');
    fixture.innerHTML=`
        <div role="menu"><button>プロジェクトの詳細</button><button>設定</button></div>
        <div role="dialog"><button>ハック</button><button>キャンセル</button></div>
        <div role="menu">
            <div role="menuitem">プロフィール</div>
            <div id="accountRow" role="menuitem"><svg width="16" height="16"></svg><span>設定</span></div>
            <div role="menuitem">別のアカウントを追加</div>
        </div>
        <div role="dialog">
            <h2>設定</h2>
            <div role="tablist">
                <div><button role="tab">プロフィール</button></div>
                <div><button role="tab">連携</button></div>
                <div id="hacksRow"><button role="tab"><span>ハック</span></button></div>
            </div>
        </div>`;
    document.body.append(fixture);
    let redrawn=false;
    window.petalMenus={
        get account() { return fixture.querySelector('#accountRow + [data-petal-settings="account"]'); },
        get hacks() { return fixture.querySelector('#hacksRow + [data-petal-settings="hacks"]'); },
        ready() {
            if (fixture.querySelectorAll('[data-petal-settings]').length!==2 ||
                ![this.account,this.hacks].every(btn=>btn?.type==='button' && btn.textContent==='Petal 設定' &&
                    btn.getAttribute('aria-haspopup')==='dialog') ||
                !this.account.querySelector('img[src^="data:image/png;base64,"]')?.naturalWidth) return false;
            if (!redrawn) {
                // Replace only the anchor. A rerender must leave exactly one working button.
                redrawn=true;
                const row=fixture.querySelector('#accountRow');
                row.after(row.cloneNode(true));
                row.remove();
                this.hacks.remove();
                return false;
            }
            return true;
        },
        dispose() { fixture.remove(); delete window.petalMenus; }
    };
})();
