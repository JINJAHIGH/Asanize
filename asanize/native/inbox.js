// Evaluated in the top document of the dedicated, non-interactive Inbox view.
// Only rendered inbox rows are read. Do not click, scroll or mutate the page.
(() => {
    if (location.origin !== '__ORIGIN__' ||
        !/^\/1\/\d+\/inbox\/\d+\/?$/.test(location.pathname)) return '';
    const base = location.pathname.replace(/\/$/, '') + '/item/';
    const rows = [];
    const seen = new Set();
    const text = element => (element?.innerText || element?.textContent || '').replace(/\s+/gu, ' ').trim();
    const encode = (str, limit) => encodeURIComponent(str.slice(0, limit).replace(/[\uD800-\uDBFF]$/u, ''));
    // Compact summaries may repeat the activity name with a count and no final period.
    const summaryKey = value => value.replace(/\s*\+\d+\s*Activit(?:y|ies)$/iu, '')
        .replace(/[。.]$/u, '').trim();
    const compact = '.InboxFeed .InboxCompactThreadBase, .InboxFeed .InboxCompactThreadBaseV2';
    const linked = '.InboxFeed-thread a[href*="/story/"], .InboxListThreadStructureV2-row a[href*="/story/"], .InboxLinkifiedThreadTitle-link[href*="/story/"], .InboxCompactThreadBase-title a[href*="/story/"], .InboxCompactThreadBaseV2-objectTitle a[href*="/story/"]';
    for (const entry of document.querySelectorAll(compact+', '+linked)) {
        if (rows.length >= 30) break;
        let row, title, path;
        if (entry.matches(compact)) {
            // The compact feed can render a DIV with no link or story ID.
            // Never convert a rejected story link into a linkless notification.
            row = entry;
            const heading = row.querySelector('.InboxCompactThreadBase-title,.InboxCompactThreadBaseV2-objectTitle');
            if (!heading || heading.closest('a') || heading.querySelector('a') || row.querySelector('a[href*="/story/"]')) continue;
            title = text(heading);
            path = 'compact';
        } else {
            const link = entry;
            if (link.origin !== location.origin || !link.pathname.startsWith(base) ||
                !/^\/1\/\d+\/inbox\/\d+\/item\/\d+\/story\/\d+$/.test(link.pathname) ||
                link.search || link.hash || link.username || link.password || seen.has(link.pathname)) continue;
            row = link.closest('.InboxFeed-thread, .InboxListThreadStructureV2-row, .InboxCompactThreadBase, .InboxCompactThreadBaseV2');
            if (!row || !link.closest('.InboxThreadHeader,.InboxThreadHeaderV2,.InboxCompactThreadBase-title,.InboxCompactThreadBaseV2-objectTitle,.InboxLinkifiedThreadTitle-link') ||
                link.closest('.InboxStory,.InboxStoryV2,.InboxCompactThreadBase-story,.InboxCompactThreadBaseV2-activitySummary')) continue;
            title = text(link);
            path = link.pathname;
            seen.add(path);
        }
        const story = row.querySelector('.InboxStory, .InboxStoryV2') || row;
        const detail = text(story.querySelector('.InboxStoryStructure-richText,.InboxStoryV2-preview,.InboxCompactThreadBase-story,.InboxCompactThreadBaseV2-activitySummary'));
        const description = text(story.querySelector('.InboxStoryStructure-content,.InboxStoryV2-title,.InboxCompactThreadBase-activityName,.InboxCompactThreadBaseV2-activityName'));
        const repeated = description && detail && summaryKey(description) === summaryKey(detail);
        const body = (repeated ? description : [description, detail].filter(Boolean).join('\n')) ||
            text(story.querySelector('.InboxStory-body,.InboxCompactThreadBase-summary'));
        const stamp = text(story.querySelector('.InboxStoryStructure-timestamp,.InboxStoryV2-timestampWrapper,.InboxCompactThreadBase-timestamp,.InboxCompactThreadBaseV2-timestamp'));
        if (!title || !body) continue;
        const recent = /たった今|数秒前|秒前|just now|seconds? ago/i.test(stamp);
        rows.push([path, encode(title, 230), encode(body, 900), recent ? '1' : '0'].join('|'));
    }
    return rows.join(';');
})()
