using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Web.Script.Serialization;
using System.Xml;

internal sealed class ApiNotice
{
    internal string Id, Workspace, Title, Body, Url;
}

// The API lists each workspace's active Inbox newest first. Advance one
// workspace by one page per request, including when catching up after sleep.
internal sealed class ApiFeed
{
    sealed class Page
    {
        public Row[] data { get; set; }
        public Cursor next_page { get; set; }
    }
    sealed class Cursor
    {
        public string offset { get; set; }
    }
    sealed class Resource
    {
        public string gid { get; set; }
        public string name { get; set; }
        public string resource_type { get; set; }
    }
    sealed class Story
    {
        public string text { get; set; }
        public string html_text { get; set; }
        public Resource assignee { get; set; }
        public Resource created_by { get; set; }
    }
    sealed class Row
    {
        public string gid { get; set; }
        public string created_at { get; set; }
        public bool? is_read { get; set; }
        public Resource created_by { get; set; }
        public string story_resource_subtype { get; set; }
        public Story story { get; set; }
        public Resource[] work_objects { get; set; }
        internal DateTimeOffset Time;
    }

    sealed class Inbox
    {
        internal string Workspace;
        internal bool Ready;
        internal DateTimeOffset Latest;
        internal readonly HashSet<string> AtLatest = new HashSet<string>();
        internal readonly HashSet<string> Cursors = new HashSet<string>();
        internal readonly List<Row> Pending = new List<Row>();
        internal readonly UnreadSnapshot Unread = new UnreadSnapshot();
        internal string Offset;

        internal void ClearPages()
        {
            Offset = null;
            Cursors.Clear();
            Pending.Clear();
        }
    }

    // Notification delivery only needs the latest rows. A badge also includes
    // older, still active rows. Never publish the subtotal of an unfinished scan.
    sealed class UnreadSnapshot
    {
        Dictionary<string, DateTimeOffset> current, pending;
        readonly HashSet<string> cursors = new HashSet<string>();
        DateTime refresh;
        bool truncated;
        internal string Offset { get; private set; }
        internal int? Count { get { return current == null ? (int?)null : truncated ? 100 : current.Count; } }

        internal void MarkRead(string id)
        {
            if (current != null && current.Remove(id) && truncated) refresh = DateTime.MinValue;
            if (pending != null) pending.Remove(id);
        }

        internal void ResetScan()
        {
            Offset = null;
            pending = null;
            cursors.Clear();
            refresh = DateTime.UtcNow.AddSeconds(30);
        }

        static void Update(Dictionary<string, DateTimeOffset> unread, Row[] rows, bool first)
        {
            // An archived item disappears from the response. Retain earlier
            // items, including ties at the page boundary, until the next scan.
            if (first && unread.Count != 0 && rows.Length != 0) {
                var oldest = rows.Min(r => r.Time);
                foreach (var id in unread.Where(p => p.Value > oldest).Select(p => p.Key).ToArray())
                    unread.Remove(id);
            }
            foreach (var row in rows) {
                if (row.is_read.Value) unread.Remove(row.gid);
                else unread[row.gid] = row.Time;
            }
        }

        internal void ObserveHead(Page page, bool catchingUp)
        {
            if (page.next_page == null || catchingUp) {
                // A burst spanning several pages already requires these requests
                // for delivery. Reuse those pages and discard any obsolete cursor.
                ResetScan();
                pending = new Dictionary<string, DateTimeOffset>();
            } else {
                if (current != null) {
                    Update(current, page.data, true);
                    if (truncated && current.Count < 100) refresh = DateTime.MinValue;
                }
                if (pending != null) {
                    Update(pending, page.data, true);
                    return;
                }
                if (DateTime.UtcNow < refresh) return;
                pending = new Dictionary<string, DateTimeOffset>();
            }
            ObserveTail(page);
            if (page.next_page == null) refresh = DateTime.MinValue;
        }

        internal void ObserveTail(Page page)
        {
            Update(pending, page.data, false);
            if (page.next_page != null && pending.Count < 100) {
                Offset = page.next_page.offset;
                if (String.IsNullOrEmpty(Offset) || Offset.Length > 4096 || !cursors.Add(Offset))
                    ResetScan();
                return;
            }
            current = pending;
            truncated = page.next_page != null;
            ResetScan();
        }
    }

    readonly JavaScriptSerializer serializer = new JavaScriptSerializer();
    readonly Inbox[] inboxes;
    readonly string userId;
    readonly HashSet<string> readDuringPoll = new HashSet<string>();
    Inbox lastPoll;
    int index;

    internal ApiFeed(IEnumerable<string> workspaceGids, string workspaceId = null, string userId = null)
    {
        this.userId = ValidGid(userId) ? userId : null;
        if (!String.IsNullOrEmpty(workspaceId)) workspaceGids = workspaceGids.Where(id => id == workspaceId);
        inboxes = workspaceGids.Where(ValidGid).Distinct().Select(id => new Inbox { Workspace = id }).ToArray();
    }

    static bool ValidGid(string id)
    {
        return !String.IsNullOrEmpty(id) && id.Length <= 64 && id.All(c => c >= '0' && c <= '9');
    }

    internal string NextPath()
    {
        readDuringPoll.Clear();
        if (inboxes.Length == 0) return null;
        var inbox = inboxes[index];
        // Never use a next_page URI as the destination of an authenticated request.
        return "/users/me/notifications?workspace=" + inbox.Workspace +
            "&limit=50&opt_fields=gid,created_at,is_read,created_by.name,story_resource_subtype," +
            "story.text,story.html_text,story.assignee.gid,story.created_by.name,work_objects.gid,work_objects.name,work_objects.resource_type" +
            (inbox.Offset == null ? "" : "&offset=" + Uri.EscapeDataString(inbox.Offset));
    }

    internal int? UnreadCount
    {
        get {
            if (inboxes.Length == 0) return null;
            int total = 0;
            bool complete = true;
            foreach (var inbox in inboxes) {
                var count = inbox.Unread.Count;
                if (!count.HasValue) complete = false;
                else total += count.Value;
                if (total >= 100) return 100;
            }
            return complete ? (int?)total : null;
        }
    }

    internal void MarkRead(string workspace, string id)
    {
        var inbox = inboxes.FirstOrDefault(i => i.Workspace == workspace);
        if (inbox == null) return;
        // A GET already in flight may return the status preceding this write.
        readDuringPoll.Add(id);
        inbox.Unread.MarkRead(id);
    }

    internal string NextUnreadPath()
    {
        if (lastPoll == null || lastPoll.Offset != null || lastPoll.Unread.Offset == null) return null;
        return "/users/me/notifications?workspace=" + lastPoll.Workspace +
            "&limit=50&opt_fields=gid,created_at,is_read&offset=" + Uri.EscapeDataString(lastPoll.Unread.Offset);
    }

    internal void AcceptUnread(string json) { lastPoll.Unread.ObserveTail(ParsePage(json)); }
    internal void SkipUnread() { lastPoll.Unread.ResetScan(); }

    internal void Skip()
    {
        if (inboxes.Length == 0) return;
        // The cursor may have expired. Retry from page one at the last
        // committed timestamp so a partial response cannot swallow a burst.
        inboxes[index].ClearPages();
        index = (index + 1) % inboxes.Length;
    }

    Page ParsePage(string json)
    {
        var page = serializer.Deserialize<Page>(json);
        if (page == null || page.data == null) throw new FormatException();
        foreach (var row in page.data) {
            if (row == null || String.IsNullOrEmpty(row.gid) || !row.is_read.HasValue ||
                !DateTimeOffset.TryParse(row.created_at, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out row.Time))
                throw new FormatException();
            if (readDuringPoll.Contains(row.gid)) row.is_read = true;
        }
        return page;
    }

    internal List<ApiNotice> Accept(string json)
    {
        var inbox = inboxes[index];
        var page = ParsePage(json);
        string offsetUsed = inbox.Offset;
        bool reachedHistory = !inbox.Ready;
        foreach (var row in page.data) {
            if (row.Time < inbox.Latest || inbox.AtLatest.Contains(row.gid)) reachedHistory = true;
            else inbox.Pending.Add(row);
        }
        var result = new List<ApiNotice>();
        if (!reachedHistory && page.next_page != null) {
            var offset = page.next_page.offset;
            if (String.IsNullOrEmpty(offset) || offset.Length > 4096 || !inbox.Cursors.Add(offset))
                throw new FormatException();
            inbox.Offset = offset;
        } else {
            // Use the creation timestamp, not a numerical ordering of opaque IDs.
            // Remember even read rows so changing read state cannot replay them.
            var seen = new HashSet<string>();
            foreach (var row in inbox.Pending.OrderBy(r => r.Time)) {
                if (!seen.Add(row.gid)) continue;
                if (inbox.Ready && !row.is_read.Value) result.Add(Notice(inbox.Workspace, row));
                if (row.Time > inbox.Latest) {
                    inbox.Latest = row.Time;
                    inbox.AtLatest.Clear();
                }
                inbox.AtLatest.Add(row.gid);
            }
            inbox.Ready = true;
            inbox.ClearPages();
        }
        if (offsetUsed == null) inbox.Unread.ObserveHead(page, inbox.Offset != null);
        else if (offsetUsed == inbox.Unread.Offset) inbox.Unread.ObserveTail(page);
        lastPoll = inbox;
        index = (index + 1) % inboxes.Length;
        return result;
    }

    // Asana returns profile URLs in plain text. Only typed user links identify mentions.
    bool FormatMentions(string html, ref string text)
    {
        if (String.IsNullOrEmpty(html)) return false;
        bool mentioned = false;
        string formatted = text;
        try {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using (var reader = XmlReader.Create(new System.IO.StringReader(html), settings)) {
                while (reader.Read()) {
                    if (reader.NodeType != XmlNodeType.Element || reader.Name != "a" ||
                        reader.GetAttribute("data-asana-type") != "user") continue;
                    if (userId != null && reader.GetAttribute("data-asana-gid") == userId) mentioned = true;
                    string href = reader.GetAttribute("href");
                    if (formatted == null || href == null || !href.StartsWith("https://app.asana.com/", StringComparison.Ordinal)) continue;
                    string name = reader.ReadString().Trim();
                    if (name.Length > 0) formatted = formatted.Replace(href, "@" + name.TrimStart('@'));
                }
            }
        } catch (XmlException) { return false; }
        text = formatted;
        return mentioned;
    }

    static string WithText(string line, string text)
    {
        return String.IsNullOrWhiteSpace(text) ? line : line + "\n" + text;
    }

    string Body(Row row)
    {
        var story = row.story ?? new Story();
        var actor = row.created_by == null ? null : row.created_by.name;
        if (String.IsNullOrWhiteSpace(actor) && story.created_by != null) actor = story.created_by.name;
        string who = String.IsNullOrWhiteSpace(actor) ? "" : actor.Trim() + " さんが";
        string text = story.text;
        switch (row.story_resource_subtype) {
            case "comment_added":
                bool mention = FormatMentions(story.html_text, ref text);
                return WithText(who + (mention ? "あなたをメンションしました" : "コメントしました"), text);
            case "assigned":
                bool mine = userId != null && story.assignee != null && story.assignee.gid == userId;
                return who + (mine ? "このタスクをあなたに割り当てました" : "このタスクの担当者を設定しました");
            case "unassigned": return who + "このタスクの担当者を解除しました";
            case "marked_complete": return who + "このタスクを完了しました";
            case "marked_incomplete": return who + "このタスクを未完了に戻しました";
            case "due_date_changed": return who + "このタスクの期日を変更しました";
            case "name_changed": return who + "このタスクの名前を変更しました";
            case "notes_changed": return who + "このタスクの説明を変更しました";
            case "liked": return who + "このタスクに「いいね！」しました";
            case "comment_liked": return who + "コメントに「いいね！」しました";
            case "attachment_added": return who + "ファイルを添付しました";
            case "daily_summary": return "今日が期日のタスクがあります";
            case "overdue_tasks_reminder": return "期限超過のタスクがあります";
            case "inbox_onboarding_integrations_story":
            case "inbox_start_state":
                return WithText("Asana さんがあなたにメッセージを送信しました", text);
            default:
                if (String.IsNullOrWhiteSpace(text)) text = "新しい通知があります。";
                return String.IsNullOrWhiteSpace(actor) ? text : WithText(actor, text);
        }
    }

    ApiNotice Notice(string workspace, Row row)
    {
        var work = (row.work_objects ?? new Resource[0]).Where(w => w != null && ValidGid(w.gid));
        var target = work.FirstOrDefault(w => w.resource_type == "task") ??
                     work.FirstOrDefault(w => w.resource_type == "project");
        return new ApiNotice {
            Id = row.gid, Workspace = workspace,
            Title = target == null || String.IsNullOrWhiteSpace(target.name) ? "Asana の受信トレイ" : target.name,
            Body = Body(row),
            Url = target == null ? null : "https://app.asana.com/1/" + workspace + "/" + target.resource_type + "/" + target.gid
        };
    }
}
