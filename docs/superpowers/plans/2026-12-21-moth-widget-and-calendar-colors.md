# Livelier widget and matching calendar colors: Implementation Plan

> **For agentic workers:** built natively in one session (superpowers:executing-plans style). Steps use checkboxes.

**Goal:** Redesign the "Coming up" widget and make an account's main calendar use the account's color.

**Architecture:** WinUIMail.Core decides what to show, in which order and in which color, and draws the small PNGs, so
all of it is testable. The app turns that into Adaptive Card data for the widget and wires up the color setting.

**Tech Stack:** C# / .NET 10, WinUI 3, Windows widgets (Adaptive Cards 1.5), xUnit.

**Spec:** docs/superpowers/specs/2026-12-21-moth-widget-and-calendar-colors-design.md

## Global Constraints

- No new package references.
- Nothing cut off at medium or large; readable in light and dark.
- Text stays text (no pictures of text).

## Review Focus

- An event title containing `${...}` or quotes: shown as typed (titles go in the data, never the template).
- An all-day or multi-day event that began before today: listed under today.
- No timed events, only all-day ones: still a sensible first block.
- An account with no saved color yet: its calendar keeps its own color.
- More events than fit: "+ N more" with the right number.

## Tasks

### Task 1: Calendar colors (Core)
**Files:** `Core/Calendar/CalendarColors.cs`, `tests/Calendar/CalendarColorsTests.cs`
**Produces:** `CalendarColors.Assign(IEnumerable<CalendarInfo>, Func<Guid, string?> accountColor, bool matchAccounts) -> IReadOnlyDictionary<long, string>`
- [ ] Tests: main matches; extras keep theirs; off restores custom then provider color; no account color; no color at all gets a fallback.
- [ ] Implement, run, commit.

### Task 2: Color setting (app)
**Files:** `AppSettings.cs`, `CalendarViewModel.cs`, `CalendarPage.xaml.cs`, `SettingsPage.xaml(.cs)`
- [ ] `AppSettings.MatchCalendarColors` (default true) with a changed event; Calendar page reloads on it and on `AccountColorChanged`.
- [ ] Picking a color for a matched main calendar sets the account's color.
- [ ] Build, commit.

### Task 3: What the widget shows (Core)
**Files:** `Core/Widgets/ComingUp.cs`, `Core/Widgets/TinyPng.cs`, `tests/Widgets/*`
**Produces:** `ComingUp.Build(events, colors, packages, now, zone, large)`; `TinyPng` with rounded shapes and PNG output.
- [ ] Tests for the first block, day groups, order of packages, limits per size, and the Review Focus lines.
- [ ] Implement, run, commit.

### Task 4: Draw it (app)
**Files:** `Widgets/MothWidgetProvider.cs`
- [ ] New card template; data from Task 3; whole card opens Moth; empty state.
- [ ] Try it in Moth Dev with made-up data; the person looks at both sizes before the PR.
