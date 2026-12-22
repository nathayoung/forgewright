namespace WinUIMail.Core.Tests;

public class HtmlBodyFrameTests
{
    [Fact]
    public void Scaled_pages_keep_the_policy_and_add_a_zoom()
    {
        var normal = WinUIMail.Core.Rendering.HtmlBodyFrame.Wrap("<p>Hi</p>", 1.0);
        Assert.Equal(WinUIMail.Core.Rendering.HtmlBodyFrame.Wrap("<p>Hi</p>"), normal);

        var large = WinUIMail.Core.Rendering.HtmlBodyFrame.Wrap("<p>Hi</p>", 1.25);
        Assert.Contains("default-src 'none'", large);
        Assert.Contains("html{zoom:1.25}", large);
        Assert.EndsWith("<p>Hi</p>", large);
    }

    [Fact]
    public void Puts_the_policy_first_and_keeps_the_message()
    {
        var html = WinUIMail.Core.Rendering.HtmlBodyFrame.Wrap("<!doctype html><html><body><p>Hi</p></body></html>");
        Assert.StartsWith("<!DOCTYPE html><meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\"", html);
        Assert.Contains("default-src 'none'", html);
        Assert.EndsWith("<html><body><p>Hi</p></body></html>", html);
        Assert.Equal(1, html.Split("<!DOCTYPE", StringSplitOptions.None).Length - 1);
    }
}
