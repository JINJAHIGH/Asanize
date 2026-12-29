internal sealed partial class BrowserForm
{
    OpeningAnimation opening;
    void PlayOpening(bool spreadOnly = false)
    {
        if (opening != null && !opening.IsDisposed) opening.Dispose();
        opening = new OpeningAnimation(spreadOnly ? SystemTheme.Dark : UiTheme.Dark, false) { Bounds = ClientRectangle };
        if (spreadOnly) opening.StartSpread();
        Controls.Add(opening);
        opening.BringToFront();
        opening.Focus();
    }
}
