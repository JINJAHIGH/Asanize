using System;
using System.Linq;

internal static class ApiFeedTests
{
    static void Check(bool condition, string scenario)
    {
        if (!condition) throw new Exception("API feed: " + scenario);
    }

    static string Row(string id, int seconds, bool read = false, string fields = "")
    {
        return "{\"gid\":\"" + id + "\",\"is_read\":" + (read ? "true" : "false") +
            ",\"created_at\":\"2026-01-01T00:00:" + seconds.ToString("00") + ".123Z\"" + fields + "}";
    }

    static string Page(string rows, string cursor = null)
    {
        return "{\"data\":[" + rows + "],\"next_page\":" + (cursor == null ? "null" :
            "{\"offset\":\"" + cursor + "\",\"uri\":\"https://bad.invalid/\"}") + "}";
    }

    static void Expect(ApiFeed feed, string page, params string[] ids)
    {
        Check(feed.Accept(page).Select(n => n.Id).SequenceEqual(ids), "unexpected notice IDs or order");
    }

    static string Body(string type, string story, string actor = "A")
    {
        var feed = new ApiFeed(new[] { "10" }, null, "42");
        Expect(feed, Page(""));
        string fields = ",\"story_resource_subtype\":\"" + type + "\",\"story\":" + story;
        if (actor != null) fields += ",\"created_by\":{\"name\":\"" + actor + "\"}";
        return feed.Accept(Page(Row("1", 1, false, fields))).Single().Body;
    }

    static void Wording()
    {
        const string comment = @"{""text"":""確認 https://app.asana.com/1/1/profile/9"",
            ""html_text"":""<body>確認 <a href='https://app.asana.com/1/1/profile/9' data-asana-gid='42' data-asana-type='user'>B &amp; C</a></body>""}";
        Check(Body("comment_added", comment) == "A さんがあなたをメンションしました\n確認 @B & C", "self mention");
        Check(Body("comment_added", comment, null) == "あなたをメンションしました\n確認 @B & C", "rule without actor");
        Check(Body("comment_added", comment.Replace("'42'", "'43'")) == "A さんがコメントしました\n確認 @B & C", "other user");
        Check(Body("comment_added", comment.Replace("'user'", "'task'")).StartsWith("A さんがコメントしました\n"), "non-user link");
        Check(Body("comment_added", @"{""text"":""本文"",""html_text"":""<body>"",""created_by"":{""name"":""B""}}", null)
            == "B さんがコメントしました\n本文", "malformed markup");
        Check(Body("assigned", @"{""assignee"":{""gid"":""42""}}") == "A さんがこのタスクをあなたに割り当てました", "assigned to me");
        Check(!Body("assigned", "null").Contains("あなた"), "unknown assignee");
        Check(Body("marked_complete", "null") == "A さんがこのタスクを完了しました", "no story");
        Check(Body("due_date_changed", "null").Contains("期日"), "date change");
        Check(Body("comment_liked", "null").Contains("コメントに"), "comment like");
        Check(Body("overdue_tasks_reminder", "null", null).Contains("期限超過"), "reminder");
        Check(Body("future", @"{""text"":""本文""}") == "A\n本文", "unknown subtype");
    }

    static void UnreadCounts()
    {
        var feed = new ApiFeed(new[] { "10", "10", "20" });
        Check(feed.UnreadCount == null, "unknown until inboxes have loaded");
        Expect(feed, Page(Row("8", 8) + "," + Row("7", 7, true), "a+/&="));
        Check(feed.UnreadCount == null && feed.NextUnreadPath() ==
            "/users/me/notifications?workspace=10&limit=50&opt_fields=gid,created_at,is_read&offset=a%2B%2F%26%3D",
            "only the cursor is reused to count older notifications");
        feed.AcceptUnread(Page(Row("8", 8) + "," + Row("6", 6), "deep"));
        Check(feed.UnreadCount == null, "do not publish a page subtotal");
        Expect(feed, Page(Row("2", 2)));
        Check(feed.UnreadCount == null && feed.NextUnreadPath() == null, "independent workspace cursors");
        Expect(feed, Page(Row("9", 9) + "," + Row("8", 8, true), "other"), "9");
        Check(feed.NextUnreadPath().EndsWith("&offset=deep"), "new arrivals do not restart the scan");
        feed.AcceptUnread(Page(Row("6", 6) + "," + Row("5", 5, true) + "," + Row("4", 4)));
        Check(feed.UnreadCount == 4, "count baseline and live arrivals once across workspaces");
        Expect(feed, Page(""));
        Check(feed.UnreadCount == 3, "archive clears an inbox");
        feed.MarkRead("10", "4");
        feed.MarkRead("10", "4");
        Check(feed.UnreadCount == 2, "successful read removes only its own ID once");
        feed.NextPath();
        feed.MarkRead("10", "9");
        Expect(feed, Page(Row("9", 9), "other"));
        Check(feed.UnreadCount == 1 && feed.NextUnreadPath() == null, "late poll cannot undo a read or rescan history");
        feed.Skip();
        feed.NextPath();
        Expect(feed, Page(Row("9", 9)));
        Check(feed.UnreadCount == 1, "later unread change and removed historical items");

        feed = new ApiFeed(new[] { "10", "20" }, "20");
        Expect(feed, Page(Row("1", 1)));
        Check(feed.UnreadCount == 1, "selected workspace only");
        Expect(feed, Page(Row("4", 4), "burst"));
        Check(feed.NextUnreadPath() == null && feed.UnreadCount == 1, "catch-up uses the existing page request");
        Expect(feed, Page(Row("3", 3) + "," + Row("1", 1)), "3", "4");
        Check(feed.UnreadCount == 3 && feed.NextUnreadPath() == null, "no duplicate history request");
        Expect(feed, Page(Row("4", 4) + "," + Row("3", 3), "older"));
        feed.SkipUnread();
        Check(feed.UnreadCount == 3 && feed.NextUnreadPath() == null, "keep committed count after history failure");
        Expect(feed, Page(""));
        Check(feed.UnreadCount == 0, "zero after clearing inbox");

        feed = new ApiFeed(new[] { "10" });
        Expect(feed, Page(Row("1", 1), "loop"));
        feed.AcceptUnread(Page(Row("1", 1), "loop"));
        Check(feed.NextUnreadPath() == null && feed.UnreadCount == null, "never loop or commit an incomplete count");
        string fifty = String.Join(",", Enumerable.Range(1, 50).Select(i => Row(i.ToString(), 1)));
        string more = String.Join(",", Enumerable.Range(51, 50).Select(i => Row(i.ToString(), 0)));
        feed = new ApiFeed(new[] { "10" });
        Expect(feed, Page(fifty, "second"));
        feed.AcceptUnread(Page(more, "third"));
        Check(feed.UnreadCount == 100 && feed.NextUnreadPath() == null, "99+ needs no further pages");
        feed.MarkRead("10", "1");
        feed.NextPath();
        Expect(feed, Page(fifty.Replace(Row("1", 1), Row("1", 1, true)), "again"));
        Check(feed.UnreadCount == 100 && feed.NextUnreadPath() != null, "recount after leaving 99+");
        feed.AcceptUnread(Page(more));
        Check(feed.UnreadCount == 99, "exact count restored");
    }

    internal static void Run()
    {
        Wording();
        UnreadCounts();
        var feed = new ApiFeed(new[] { null, "12#3", "" });
        Check(feed.NextPath() == null, "empty workspace list");
        feed.Skip();
        feed = new ApiFeed(new[] { "10", "20" }, "20");
        Check(feed.NextPath().Contains("workspace=20&"), "filter before first poll");
        feed.Skip();
        Check(feed.NextPath().Contains("workspace=20&"), "stay in selected workspace");
        Check(new ApiFeed(new[] { "10" }, "20").NextPath() == null, "no fallback to a different workspace");
        feed = new ApiFeed(new[] { "10", "10", "20" });
        var path = feed.NextPath();
        Check(path.StartsWith("/users/me/notifications?workspace=10&") && path.Contains("story.text") &&
            path.Contains("story_resource_subtype") && path.Contains("story.html_text") && path.Contains("story.assignee.gid") &&
            path.Contains("work_objects.name") && path.Contains("is_read"), "request path");
        Expect(feed, Page(Row("100", 1), "old"));
        Check(feed.NextPath().Contains("workspace=20&"), "workspace rotation");
        Expect(feed, Page(""));
        Check(feed.NextPath() == path, "initial baseline does not fetch more history");
        Expect(feed, Page(Row("5", 5) + "," + Row("4", 4), "abc+/&="));
        Expect(feed, Page(Row("4", 3)), "4");
        Check(feed.NextPath() == path + "&offset=abc%2B%2F%26%3D", "opaque cursor escaping");
        Expect(feed, Page(Row("4", 4) + "," + Row("9", 3) + "," + Row("7", 2, true) + "," + Row("100", 1),
            "older"), "9", "4", "5");
        feed.Skip();
        Check(feed.NextPath() == path, "stop at history");
        Expect(feed, Page(Row("17", 8), "expired"));
        Expect(feed, Page(""));
        feed.Skip(); // Workspace 10 cursor expired.
        Expect(feed, Page(""));
        Check(feed.NextPath() == path, "retry after failed next page");
        Expect(feed, Page(Row("18", 9) + "," + Row("17", 8)), "17", "18");

        feed = new ApiFeed(new[] { "10" });
        Expect(feed, Page(Row("1", 1)));
        Expect(feed, Page(Row("1", 1) + "," + Row("2", 1) + "," + Row("3", 0)), "2");
        Expect(feed, Page(Row("2", 1) + "," + Row("1", 1)));
        Expect(feed, Page(Row("4", 2, true)));
        Expect(feed, Page(""));
        Expect(feed, Page(Row("4", 2)));
        Expect(feed, Page(Row("5", 3), "loop"));
        try { feed.Accept(Page(Row("5", 3), "loop")); throw new Exception("Repeated cursor accepted"); }
        catch (FormatException) { feed.Skip(); }
        foreach (string bad in new[] { "{}", Page(Row("6", 4) + ",null"), "{\"data\":[{}]}" }) {
            try { feed.Accept(bad); throw new Exception("Invalid API data accepted"); }
            catch (FormatException) { feed.Skip(); }
        }
        Expect(feed, Page(Row("6", 4) + "," + Row("5", 3)), "5", "6");

        const string fields = @",""created_by"":{""name"":""A""},""story"":{""text"":""こんにちは""},
            ""work_objects"":[{""resource_type"":""project"",""gid"":""99""},
            {""resource_type"":""task"",""gid"":""42"",""name"":""確認"",""permalink_url"":""https://bad.invalid""}]";
        var task = feed.Accept(Page(Row("7", 5, false, fields))).Single();
        Check(task.Title == "確認" && task.Body == "A\nこんにちは" && task.Workspace == "10" &&
            task.Url == "https://app.asana.com/1/10/task/42", "comment and trusted task URL");
        var reminder = feed.Accept(Page(Row("8", 6, false, @",""story"":null,""created_by"":null,
            ""work_objects"":[null,{""resource_type"":""task"",""gid"":""9/../../""}]"))).Single();
        Check(reminder.Url == null && !String.IsNullOrEmpty(reminder.Body), "unavailable story fallback");
        var project = feed.Accept(Page(Row("9", 7, false, @",""work_objects"":[
            {""resource_type"":""project"",""gid"":""91""}]"))).Single();
        Check(project.Url == "https://app.asana.com/1/10/project/91", "project URL");
    }
}
