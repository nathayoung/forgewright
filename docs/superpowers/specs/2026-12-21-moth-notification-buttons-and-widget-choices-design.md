# Notification buttons and widget choices

Date: 2026-12-21. Approved in conversation.

## Why
Moth should be small but largely customizable. Mail notifications always have the same two buttons, calendar
reminders have none, and the widget can't be told what to show.

## Notification buttons
- Settings > Notifications and background: up to three buttons, in the person's order, for new mail and for reminders.
- Mail: Mark as read, Archive, Delete, Flag, Pin, Snooze until tomorrow, Junk, Reply. Starts with Mark as read, Archive.
- Reply puts a text box on the notification. The answer goes through the Outbox with the usual undo-send delay, with the
  account's signature if replies have one. A reply that can't be queued must not lose what was typed.
- Reminders: Join, Snooze 5 min, Snooze until it starts, Dismiss. Starts with Join, Snooze 5 min.
- Join only shows when the event has a meeting link (https only); Windows opens it. "Until it starts" only shows before
  the start.
- Snoozed reminders are kept in memory: like all reminders, they need Moth running.
- None of the buttons opens Moth's window.

## Widget choices
- The widget's ... > Customize turns Unread mail, Calendar and Packages on or off, for each pinned widget by itself.
- Unread mail starts off: anyone who can see the screen could read it. It shows the Inbox count and the newest messages.
- A section that is off, or has nothing to show, leaves its room to the others.

## Approaches
- Widget choices in the widget's own menu (picked) or in Moth's Settings. The menu is where Windows puts it and lets two
  widgets differ; Settings could only hold one choice for all.
- Reminder snooze by Moth (picked) or by Windows' built-in snooze. Windows' own needs a drop-down on every reminder and
  can't wait until the start.

## Not included
Buttons on package and snoozed-mail notifications; opening the clicked message from the widget.
