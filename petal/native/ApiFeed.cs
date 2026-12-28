using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Web.Script.Serialization;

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
        public string text { get; set; }
    }
    sealed class Row
    {
        public string gid { get; set; }
        public string created_at { get; set; }
        public bool? is_read { get; set; }
        public Resource created_by { get; set; }
        public Resource story { get; set; }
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
        internal string Offset;

        internal void ClearPages()
        {
            Offset = null;
            Cursors.Clear();
            Pending.Clear();
        }
    }

    readonly JavaScriptSerializer serializer = new JavaScriptSerializer();
    readonly Inbox[] inboxes;
    int index;

    internal ApiFeed(IEnumerable<string> workspaceGids, string workspaceId = null)
    {
        if (!String.IsNullOrEmpty(workspaceId)) workspaceGids = workspaceGids.Where(id => id == workspaceId);
        inboxes = workspaceGids.Where(ValidGid).Distinct().Select(id => new Inbox { Workspace = id }).ToArray();
    }

    static bool ValidGid(string id)
    {
        return !String.IsNullOrEmpty(id) && id.Length <= 64 && id.All(c => c >= '0' && c <= '9');
    }

    internal string NextPath()
    {
        if (inboxes.Length == 0) return null;
        var inbox = inboxes[index];
        // Never use a next_page URI as the destination of an authenticated request.
        return "/users/me/notifications?workspace=" + inbox.Workspace +
            "&limit=50&opt_fields=gid,created_at,is_read,created_by.name,story.text,work_objects.gid,work_objects.name,work_objects.resource_type" +
            (inbox.Offset == null ? "" : "&offset=" + Uri.EscapeDataString(inbox.Offset));
    }

    internal void Skip()
    {
        if (inboxes.Length == 0) return;
        // The cursor may have expired. Retry from page one at the last
        // committed timestamp so a partial response cannot swallow a burst.
        inboxes[index].ClearPages();
        index = (index + 1) % inboxes.Length;
    }

    internal List<ApiNotice> Accept(string json)
    {
        var inbox = inboxes[index];
        var page = serializer.Deserialize<Page>(json);
        if (page == null || page.data == null) throw new FormatException();
        bool reachedHistory = !inbox.Ready;
        foreach (var row in page.data) {
            if (row == null || String.IsNullOrEmpty(row.gid) || !row.is_read.HasValue ||
                !DateTimeOffset.TryParse(row.created_at, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out row.Time))
                throw new FormatException();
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
        index = (index + 1) % inboxes.Length;
        return result;
    }

    static ApiNotice Notice(string workspace, Row row)
    {
        var work = (row.work_objects ?? new Resource[0]).Where(w => w != null && ValidGid(w.gid));
        var target = work.FirstOrDefault(w => w.resource_type == "task") ??
                     work.FirstOrDefault(w => w.resource_type == "project");
        var text = row.story == null ? null : row.story.text;
        var actor = row.created_by == null ? null : row.created_by.name;
        if (String.IsNullOrWhiteSpace(text)) text = "新しい通知があります。";
        return new ApiNotice {
            Id = row.gid, Workspace = workspace,
            Title = target == null || String.IsNullOrWhiteSpace(target.name) ? "Asana の受信トレイ" : target.name,
            Body = String.IsNullOrWhiteSpace(actor) ? text : actor + "\n" + text,
            Url = target == null ? null : "https://app.asana.com/1/" + workspace + "/" + target.resource_type + "/" + target.gid
        };
    }
}
