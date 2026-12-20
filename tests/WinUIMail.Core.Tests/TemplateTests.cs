using System.Globalization;
using WinUIMail.Core.Model;
using WinUIMail.Core.Sending;

namespace WinUIMail.Core.Tests;

public class TemplateTests
{
    private static readonly DateOnly Today = new(2026, 12, 20);

    [Fact]
    public void Fill_puts_in_names_and_date()
    {
        var text = TemplateText.Fill("Hi {First Name}, {name}. — {my name}, {date}", new EmailAddress("Baker, Ann", "ann@x.com"), "Nate",
            Today, CultureInfo.InvariantCulture);
        Assert.Equal("Hi Ann, Ann Baker. — Nate, Sunday, 20 December 2026", text);
    }

    [Fact]
    public void Fill_drops_placeholders_with_nothing_to_put_in()
    {
        Assert.Equal("Hi,", TemplateText.Fill("Hi {first name},", null, null, Today));
        Assert.Equal("Hi,", TemplateText.Fill("Hi {first name},", new EmailAddress(null, "ann@x.com"), null, Today));
    }

    [Fact]
    public async Task Store_starts_with_quick_replies_and_saves_changes()
    {
        var dir = Directory.CreateTempSubdirectory("moth-templates-").FullName;
        try
        {
            var store = new TemplateStore(Path.Combine(dir, "templates.json"));
            var starters = await store.GetAsync(TemplateKind.QuickReply);
            Assert.Equal(TemplateStore.Starters.Count, starters.Count);
            Assert.Empty(await store.GetAsync(TemplateKind.Template));

            var t = new MessageTemplate { Kind = TemplateKind.Template, Name = "Invoice", Subject = "Invoice {date}", Body = "Attached." };
            await store.SaveAsync(t);
            await store.SaveAsync(t with { Body = "Attached, thanks." });
            await store.DeleteAsync(starters[0].Id);
            await store.MoveAsync(starters[2].Id, -1);

            var again = new TemplateStore(Path.Combine(dir, "templates.json"));
            Assert.Equal("Attached, thanks.", Assert.Single(await again.GetAsync(TemplateKind.Template)).Body);
            Assert.Equal([starters[2].Id, starters[1].Id, starters[3].Id], (await again.GetAsync(TemplateKind.QuickReply)).Select(q => q.Id));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void Label_falls_back_to_the_text()
    {
        Assert.Equal("Thanks!", new MessageTemplate { Body = "Thanks!\nMore" }.Label);
        Assert.Equal("Name", new MessageTemplate { Name = " Name ", Body = "x" }.Label);
    }
}
