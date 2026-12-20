using WinUIMail.Core.Mail;

namespace WinUIMail.Core.Tests.Mail;

public class CalendarInviteTests
{
    private const string Request = """
        BEGIN:VCALENDAR
        METHOD:REQUEST
        PRODID:Microsoft Exchange Server 2010
        VERSION:2.0
        BEGIN:VTIMEZONE
        TZID:W. Europe Standard Time
        END:VTIMEZONE
        BEGIN:VEVENT
        ORGANIZER;CN="Boss, The":mailto:boss@example.com
        ATTENDEE;ROLE=REQ-PARTICIPANT;PARTSTAT=NEEDS-ACTION;RSVP=TRUE;CN=User:mailto:user@example.com
        DESCRIPTION;LANGUAGE=en-US:Agenda\, notes
        UID:040000008200E00074C5B7101A82E008
        SUMMARY;LANGUAGE=en-US:Planning\, Q1
        DTSTART;TZID=W. Europe Standard Time:20270105T100000
        DTEND;TZID=W. Europe Standard Time:20270105T113000
        LOCATION;LANGUAGE=en-US:Room 4
        SEQUENCE:2
        BEGIN:VALARM
        ACTION:DISPLAY
        DESCRIPTION:REMINDER
        TRIGGER;RELATED=START:-PT15M
        END:VALARM
        END:VEVENT
        END:VCALENDAR
        """;

    [Fact]
    public void Reads_the_event_from_an_Outlook_invitation()
    {
        var invite = CalendarInvite.Parse(Request)!;
        Assert.Equal("REQUEST", invite.Method);
        Assert.True(invite.WantsAnswer);
        Assert.Equal("Planning, Q1", invite.Title);
        Assert.Equal("Room 4", invite.Location);
        Assert.Equal("boss@example.com", invite.OrganizerEmail);
        Assert.Equal("Boss, The", invite.OrganizerName);
        Assert.Equal(2, invite.Sequence);
        Assert.False(invite.IsAllDay);
        // 10:00 in Central Europe in January is 09:00 UTC.
        Assert.Equal(new DateTimeOffset(2027, 1, 5, 9, 0, 0, TimeSpan.Zero), invite.StartUtc);
        Assert.Equal(TimeSpan.FromMinutes(90), invite.EndUtc - invite.StartUtc);
        Assert.Equal(["user@example.com"], invite.AttendeeEmails);
    }

    [Fact]
    public void All_day_and_utc_times_and_folded_lines()
    {
        var allDay = CalendarInvite.Parse("BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:1\r\nSUMMARY:Off\r\n site\r\nDTSTART;VALUE=DATE:20270110\r\nDTEND;VALUE=DATE:20270112\r\nEND:VEVENT\r\nEND:VCALENDAR")!;
        Assert.True(allDay.IsAllDay);
        Assert.Equal("Offsite", allDay.Title);
        Assert.Equal(new DateOnly(2027, 1, 10), allDay.StartDate);
        Assert.Equal(new DateOnly(2027, 1, 11), allDay.LastDate);

        var utc = CalendarInvite.Parse("BEGIN:VEVENT\nUID:2\nDTSTART:20270110T150000Z\nDURATION:PT45M\nEND:VEVENT")!;
        Assert.Equal(new DateTimeOffset(2027, 1, 10, 15, 0, 0, TimeSpan.Zero), utc.StartUtc);
        Assert.Equal(TimeSpan.FromMinutes(45), utc.EndUtc - utc.StartUtc);
        Assert.False(utc.WantsAnswer); // no organizer

        Assert.Null(CalendarInvite.Parse("BEGIN:VCALENDAR\nEND:VCALENDAR"));
    }

    [Fact]
    public void Reply_carries_uid_sequence_and_the_answer()
    {
        var invite = CalendarInvite.Parse(Request)!;
        var reply = invite.BuildReply("user@example.com", "User", InviteResponse.Tentative, new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero));
        Assert.Contains("METHOD:REPLY", reply);
        Assert.Contains("UID:040000008200E00074C5B7101A82E008", reply);
        Assert.Contains("SEQUENCE:2", reply);
        Assert.Contains("ATTENDEE;PARTSTAT=TENTATIVE;CN=\"User\":mailto:user@example.com", reply);
        Assert.Contains("DTSTART;TZID=W. Europe Standard Time:20270105T100000", reply);
        Assert.Contains("SUMMARY:Planning\\, Q1", reply);
        Assert.Equal("Tentative: Planning, Q1", invite.ReplySubject(InviteResponse.Tentative));
        var parsedBack = CalendarInvite.Parse(reply)!;
        Assert.Equal("REPLY", parsedBack.Method);
        Assert.Equal(invite.StartUtc, parsedBack.StartUtc);
    }
}
