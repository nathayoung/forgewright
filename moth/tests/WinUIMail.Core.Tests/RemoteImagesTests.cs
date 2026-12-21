using System.Net;
using WinUIMail.Core.Mail;
using WinUIMail.Core.Rendering;

namespace WinUIMail.Core.Tests;

public class RemoteImagesTests
{
    private const string Newsletter =
        "<p><img src=\"https://cdn.example/hero.jpg\" srcset=\"https://cdn.example/hero2.jpg 2x\">" +
        "<img src=\"https://track.example/open.gif\" width=\"1\" height=\"1\">" +
        "<img src=\"https://track.example/open2.gif\" style=\"display:none\">" +
        "<div style=\"display:none\"><img src=\"https://track.example/open3.gif\"></div>" +
        "<img src=\"http://plain.example/a.jpg\"><img src=\"https://user:pw@cdn.example/b.jpg\">" +
        "<img src=\"https://cdn.example/hero.jpg\"></p>";

    [Fact]
    public void Finds_only_visible_pictures_on_secure_addresses()
    {
        Assert.Equal(["https://cdn.example/hero.jpg"], RemoteImages.Find(Newsletter));
        Assert.Empty(RemoteImages.Find("<p>Hi <img src=\"data:image/png;base64,AAAA\"></p>"));
        Assert.Empty(RemoteImages.Find(null));
    }

    [Fact]
    public void Replace_leaves_trackers_alone()
    {
        var html = RemoteImages.Replace(Newsletter, _ => "data:image/png;base64,AAAA");
        Assert.DoesNotContain("hero", html);
        Assert.Contains("https://track.example/open.gif", html); // still there for the page's policy to block
    }

    [Fact]
    public void The_page_with_pictures_still_allows_nothing_from_the_sender()
    {
        var page = HtmlBodyFrame.Wrap("<p>Hi</p>", 1.0, pictures: true);
        Assert.Contains($"img-src data: cid: {RemoteImages.PlaceholderOrigin};", page);
        Assert.Contains("default-src 'none'", page);
        Assert.DoesNotContain(RemoteImages.PlaceholderOrigin, HtmlBodyFrame.Wrap("<p>Hi</p>", 1.25));
    }

    [Fact]
    public void Pictures_without_a_description_are_kept_only_when_shown()
    {
        static int Images(MailDocument d) => d.Blocks.OfType<MailParagraph>().SelectMany(p => p.Inlines).OfType<MailImage>().Count();
        const string html = "<p>Hi <img src=\"https://cdn.example/hero.jpg\"></p>";
        Assert.Equal(0, Images(MailHtmlConverter.Convert(html)));
        Assert.Equal(1, Images(MailHtmlConverter.Convert(html, showRemoteImages: true)));
    }

    private sealed class Server(Func<Uri, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            lock (Requests) Requests.Add(request);
            return Task.FromResult(answer(request.RequestUri!));
        }
    }

    private static HttpResponseMessage File(byte[] data, string type)
    {
        var content = new ByteArrayContent(data);
        content.Headers.ContentType = new(type);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    private static HttpResponseMessage MovedTo(string address)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = new Uri(address, UriKind.RelativeOrAbsolute);
        return response;
    }

    [Fact]
    public async Task Downloads_each_picture_once_and_says_nothing_about_the_reader()
    {
        var server = new Server(_ => File([1, 2, 3], "image/png"));
        using var loader = new RemoteImageLoader(server);
        var first = await loader.GetAsync("https://cdn.example/a.png");
        Assert.Equal([1, 2, 3], first!.Data);
        Assert.Same(first, await loader.GetAsync("https://cdn.example/a.png"));

        var request = Assert.Single(server.Requests);
        Assert.Equal(["Accept", "User-Agent"], request.Headers.Select(h => h.Key).Order());
        Assert.Equal("Mozilla/5.0", request.Headers.UserAgent.ToString());
    }

    [Fact]
    public async Task Refuses_what_is_not_a_picture_too_big_or_not_secure()
    {
        var server = new Server(uri => uri.AbsolutePath switch
        {
            "/page" => File([1], "text/html"),
            "/svg" => File([1], "image/svg+xml"),
            "/big" => File(new byte[RemoteImageLoader.MaxImageBytes + 1], "image/png"),
            "/downgrade" => MovedTo("http://cdn.example/a.png"),
            "/loop" => MovedTo("/loop"),
            "/moved" => MovedTo("/a.png"),
            "/a.png" => File([9], "image/png"),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        });
        using var loader = new RemoteImageLoader(server);
        foreach (var path in new[] { "page", "svg", "big", "downgrade", "loop", "gone" })
            Assert.Null(await loader.GetAsync($"https://cdn.example/{path}"));
        Assert.Null(await loader.GetAsync("http://cdn.example/a.png"));
        Assert.Equal([9], (await loader.GetAsync("https://cdn.example/moved"))!.Data);
        Assert.DoesNotContain(server.Requests, r => r.RequestUri!.Scheme != "https");
    }

    [Fact]
    public async Task Embedding_never_contacts_trackers()
    {
        var server = new Server(_ => File([1, 2, 3], "image/png"));
        using var loader = new RemoteImageLoader(server);
        var html = await loader.EmbedAsync(Newsletter);
        Assert.Contains("data:image/png;base64,AQID", html);
        Assert.Equal("cdn.example", Assert.Single(server.Requests).RequestUri!.Host);
    }

    [Theory]
    [InlineData("8.8.8.8", true)]
    [InlineData("172.32.0.1", true)]
    [InlineData("2606:4700::1111", true)]
    [InlineData("127.0.0.1", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("172.16.0.1", false)]
    [InlineData("192.168.1.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("::ffff:192.168.1.1", false)]
    public void Only_public_addresses_are_contacted(string address, bool allowed) =>
        Assert.Equal(allowed, RemoteImageLoader.IsPublic(IPAddress.Parse(address)));

    [Fact]
    public async Task The_real_downloader_refuses_this_pc()
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var loader = new RemoteImageLoader();
        Assert.Null(await loader.GetAsync($"https://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/a.png"));
        Assert.False(listener.Pending());
    }

    [Fact]
    public async Task Pictures_and_theme_are_remembered_next_to_other_marks_and_can_be_undone()
    {
        await using var t = await TempStore.CreateAsync();
        var account = TestAccounts.Create();
        await t.Store.SaveAccountAsync(account);
        var mark = new MessageMark { AccountId = account.Id, Key = "<a@example.com>", ShowImages = true };

        await t.Store.SaveMarkAsync(mark);
        Assert.Equal(mark, Assert.Single(await t.Store.GetMarksAsync()));
        await t.Store.SaveMarkAsync(mark with { Pinned = true, ShowImages = false });
        Assert.False(Assert.Single(await t.Store.GetMarksAsync()).ShowImages);
        await t.Store.SaveMarkAsync(mark with { ShowImages = false, Theme = MessageTheme.Light });
        Assert.Equal(MessageTheme.Light, Assert.Single(await t.Store.GetMarksAsync()).Theme);
        await t.Store.SaveMarkAsync(mark with { ShowImages = false });
        Assert.Empty(await t.Store.GetMarksAsync());
    }
}
