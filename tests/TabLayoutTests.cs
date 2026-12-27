using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

// Real controls and real WebViews on the isolated fixture. These checks call
// the layout and grouping methods without emulating a mouse or keyboard.
internal static class TabLayoutTests
{
    internal static async Task Verify(BrowserForm form)
    {
        var a = new RectangleF(0,0,100,32);
        var b = new RectangleF(300,0,100,32);
        var middle = BrowserForm.Slide(a,b,.5f,false);
        TransferTests.Check(BrowserForm.Slide(a,b,0,false)==a && BrowserForm.Slide(a,b,1,false)==b &&
            middle.X>0 && middle.X<300 && middle.Width>100 && middle.Height==32,"Selection motion bounds");
        var tabs = TransferTests.Tabs(form);
        var anchor = tabs.Single();
        await form.OpenHome();
        var other = tabs.Last();
        await TransferTests.Ready(other);
        var core = other.View.CoreWebView2;
        await core.ExecuteScriptAsync("history.replaceState(null,'','?task=2'); document.querySelector('input').value='preserved'");
        for (int i = 0; i < 100 && !core.Source.EndsWith("?task=2"); i++) await Task.Delay(20);
        TransferTests.Check(core.Source.EndsWith("?task=2"), "The fixture did not navigate to a distinct URL");

        form.ApplyTabLayout(true, false);
        await Task.Yield();
        var first = anchor.Header;
        var second = other.Header;
        var strip = (TabStrip)first.Parent;
        form.SelectTab(anchor);
        if (SystemInformation.IsMenuAnimationEnabled && !SystemInformation.HighContrast) {
            TransferTests.Check(!strip.Highlight.IsEmpty,"Missing vertical slide");
            await Task.Delay(65);
            TransferTests.Check(strip.Highlight.Top<second.Top && strip.Highlight.Top>=first.Top-4,"Vertical motion");
        }
        form.SelectTab(other);
        await Task.Delay(290);
        TransferTests.Check(strip.Highlight.IsEmpty && second.Selected,"Slide did not settle");
        int expandedWidth = first.Width;
        TransferTests.Check(first.Left == second.Left && second.Top >= first.Bottom && other.CloseButton.Visible,
            "Expanded tabs must stack vertically and retain close controls");
        TransferTests.Check(form.DropIndex(second.PointToScreen(new Point(8, 1))) == 1 &&
            form.DropIndex(second.PointToScreen(new Point(8, second.Height-2))) == 2, "Vertical drop targets ignore the Y axis");
        TransferTests.Check(first.Parent.Parent.Right <= other.View.Parent.Left,
            "Vertical bar overlaps the selected page");
        var organize = first.ContextMenuStrip.Items.OfType<ToolStripMenuItem>().Single(i => i.Text == "タブを整理");
        TransferTests.Check(organize.DropDownItems.Cast<ToolStripItem>().Select(i => i.Text)
            .SequenceEqual(new[] { "以降のタブを閉じる", "以外を閉じる", "重複を整理" }), "Incorrect bulk actions");

        form.ApplyTabLayout(true, true);
        TransferTests.Check(first.Width < expandedWidth && second.CompactNumber == 2 && !other.CloseButton.Visible &&
            !String.IsNullOrEmpty(second.AccessibleName), "Collapsed tab identity or control visibility failed");
        await form.OpenHome();
        var duplicate = tabs.Last();
        await TransferTests.Ready(duplicate);
        TransferTests.Check(duplicate.Header.CompactNumber == 3, "Collapsed tabs lost numbering when adding a tab");
        await form.CloseGroup(anchor, BrowserForm.TabGroup.Duplicates);
        TransferTests.Check(duplicate.Closed && tabs.SequenceEqual(new[] { anchor, other }),
            "Duplicate cleanup failed to preserve the clicked tab and the same-titled distinct URL");
        await form.OpenHome();
        var tail = tabs.Last();
        await TransferTests.Ready(tail);
        await form.CloseGroup(other, BrowserForm.TabGroup.After);
        TransferTests.Check(tail.Closed && tabs.SequenceEqual(new[] { anchor, other }) && other.Header.Selected,
            "Closing later tabs changed the clicked tab or the prefix");

        form.ApplyTabLayout(false, false);
        await Task.Yield();
        TransferTests.Check(first.Top == second.Top && first.Right <= second.Left && other.CloseButton.Visible &&
            second.CompactNumber == 0, "Switching back to horizontal tabs failed");
        TransferTests.Check(core == other.View.CoreWebView2 &&
            await core.ExecuteScriptAsync("document.querySelector('input').value") == "\"preserved\"",
            "Tab layout or cleanup replaced a retained WebView");
        await form.CloseGroup(anchor, BrowserForm.TabGroup.Others);
        await form.CloseGroup(anchor, BrowserForm.TabGroup.Others);
        TransferTests.Check(other.Closed && tabs.Single() == anchor && anchor.Header.Selected && form.Visible,
            "Closing other tabs must leave the clicked tab visible, even when it is the only one");
        var opening = form.OpenHome();
        var added = tabs.Last();
        if (SystemInformation.IsMenuAnimationEnabled && !SystemInformation.HighContrast)
            TransferTests.Check(added.Header.Reveal<1,"Missing open animation");
        await opening;
        await TransferTests.Ready(added);
        await Task.Delay(270);
        TransferTests.Check(added.Header.Reveal==1 && added.Header.Width==first.Width,"Opening did not settle");
        var close = (Task<bool>)typeof(BrowserForm).GetMethod("CloseTab",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(form,new object[]{added});
        TransferTests.Check(await close && added.Closed && anchor.Header.Selected,"Animated close failed");
        if (SystemInformation.IsMenuAnimationEnabled && !SystemInformation.HighContrast)
            TransferTests.Check(strip.Controls.Count==3,"No closing animation");
        await Task.Delay(290);
        TransferTests.Check(strip.Controls.Count==2 && strip.Highlight.IsEmpty && first.Width>0,"Header cleanup after close");
        Program.Log("verify-tab-layout-compact-drop-bulk-actions-and-motion");
    }
}
