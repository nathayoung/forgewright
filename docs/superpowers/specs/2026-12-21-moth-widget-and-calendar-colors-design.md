# Moth: a livelier "Coming up" widget, and calendar colors that match accounts

**Why:** the widget works but is "just a list", and its buttons get cut off when it is full. Accounts and calendars
both have colors, but the same account can be blue in the folder list and green on the calendar.

## Widget

- The event happening now (else the next one) gets its own block: tinted with its calendar's color, with a progress
  bar and time left, or "in 25 min".
- Later events are grouped by day, each with a thin bar in its calendar's color. "and 2 more" when they don't all fit.
- Packages show four steps: shipped, on the way, out for delivery, delivered. Out for delivery is green and comes
  first; problems are red; no news is gray.
- No buttons. Clicking anything opens Moth. It still refreshes every 5 minutes.
- Nothing at all to show: a small moth and "Nothing coming up".
- Must fit both sizes (medium, large) without cutting anything off, in light and dark.

## Colors

- An account's main calendar uses the account's color: folder list, Calendar page, widget.
- Changing the color in Settings or on the Calendar page changes both.
- Other calendars keep their own colors.
- Settings switch "Match calendar colors to accounts", on by default. Off brings back the earlier colors.

## Approaches

1. **Windows' own text and layout, small pictures for color and progress** (chosen): sharp text, works with screen
   readers, follows light and dark.
2. The whole widget as one picture: free layout, but blurry text that screen readers can't read.
3. Only recolor the current list: least work, still a list.

## Not now

Choosing what the widget shows; unread mail; opening the clicked event or package itself.

## Left to the builder

Exact spacing, how many rows fit each size, and how the small pictures are made (no new dependency: keep Moth small).
What to show and in which order is worked out in WinUIMail.Core, so it can be tested.
