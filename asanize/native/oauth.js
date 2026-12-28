// OOB fallback only. Never read login inputs, passwords, cookies or page storage.
(() => {
    if (window !== window.top || location.origin !== 'https://app.asana.com' ||
        !/^\/-\/(login[^/]*|oauth_(authorize|code|success|redirect|oob|result|authorize_success))\/?$/.test(location.pathname)) return '';
    if (!window.__asanizeOAuthAction) {
        window.__asanizeOAuthAction = true;
        const hide = () => window.chrome.webview.postMessage('asanize.oauth.action');
        document.addEventListener('submit', hide, true);
        document.addEventListener('click', event => {
            if (event.isTrusted && event.target.closest('button,[role="button"],input[type="submit"]')) hide();
        }, true);
    }
    if (location.pathname.startsWith('/-/login')) return '';
    const text = (document.body?.innerText || '').trim().slice(0, 4096);
    if (/forbidden_scopes|invalid_scope|invalid_client|invalid_request|redirect_uri_mismatch|invalid_redirect_uri/i.test(text)) return 'failed';
    if (/\baccess_denied\b|access (was |has been )?denied|アクセスが拒否されました/i.test(text)) return 'denied';
    if (document.querySelector('input[type=password],input[type=email],input[autocomplete=one-time-code]')) return '';
    const label = /authorization code|authorisation code|your (?:access )?code|copy (?:and paste )?(?:this |the )?(?:following )?code|認可コード|承認コード|以下のコード|認証コードをコピー/i;
    if (!label.test(text) && !/^\/-\/oauth_(code|success|oob|authorize_success)/.test(location.pathname))
        return document.querySelector('form, button, [role="button"]') ? '' : 'allow-manual';
    const candidates = new Set();
    const accept = value => {
        const code = (value || '').trim();
        if (/^[a-zA-Z0-9._~+\/:=-]{8,2048}$/.test(code) && !/^https?:/i.test(code)) candidates.add(code);
    };
    for (const node of document.querySelectorAll('code,pre,input[readonly],textarea[readonly],#authorization_code,[data-testid="authorization-code"]')) {
        if (node.getClientRects().length && (!node.type || /^(text|textarea)$/.test(node.type))) accept(node.value || node.innerText);
    }
    if (!candidates.size) {
        for (const line of text.split(/\r?\n/)) {
            if (label.test(line)) accept(line.split(/[:：]\s+/).pop());
            else if (line.trim().length >= 16) accept(line);
        }
    }
    return candidates.size === 1 ? 'code:' + [...candidates][0] : 'manual';
})()
