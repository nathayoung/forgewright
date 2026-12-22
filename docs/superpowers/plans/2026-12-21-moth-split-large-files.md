# Split Moth's Three Largest Files Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Split `MailListViewModel.cs` (1,193 lines), `MainWindow.xaml.cs` (1,006) and `CalendarPage.xaml.cs` (881) into feature-named partial-class files, so each feature is easy to find, without changing what Moth does.

**Architecture:** Each class is already `partial`. Members move, unchanged, into new `<Class>.<Feature>.cs` files beside the original, following the pattern already used for `MailPage.*.cs`, `SettingsPage.*.cs` and `MailService.*.cs` (PR #60). Each new file starts with a one-line `// <what this file holds>` comment. Nothing is renamed or rewritten. One task per class, one pull request per task, each merged to `develop` before the next starts.

**Tech Stack:** C# 14 / .NET 10, WinUI 3 (Windows App SDK), CommunityToolkit.Mvvm, xUnit (core tests only).

**Spec:** No separate spec. The requirement is item 3 of the code review in this session: "split each by feature, the way we did Settings", behavior unchanged.

## Global Constraints

- Code is moved, never edited. The only allowed edits: `using` lines, the new file-header comments, and comments that name an old file location.
- Every member keeps its exact text, including its `///` doc comment and attributes (`[RelayCommand]`, `[ObservableProperty]`, `[DllImport]`/`[LibraryImport]`). Old `// ----- section -----` divider lines are dropped; the file name replaces them.
- Overloads that share a name (for example both `DeleteAsync` methods) move together, to the file listed below.
- File naming: `<Class>.<Feature>.cs` in the class's folder. The main file keeps the constructor, fields used everywhere, and anything not listed.
- Both configurations must build with 0 warnings: `dotnet build Moth.slnx -c Debug -p:Platform=x64` and the same with `-c Release -p:GenerateAppxPackageOnBuild=false -p:AppxPackageSigningEnabled=false`. Release matters: `#if MOTH_DEV` code only compiles there.
- `using` lines in new files: System first, then alphabetical, and no unused ones. Check both configurations (see the move-check below).
- Work happens in `D:\GitHub\forgewright\moth`. Branch from an up-to-date `develop`, open a PR to `develop`, and merge when CI passes (the user doesn't review Moth Dev).
- Never delete `src/Moth/bin`: Moth Dev runs from it.

### Move-check (run in every task)

This proves no line of code was lost or duplicated. Save it once as `C:\Users\natha\AppData\Local\Temp\claude\s\193614450694\scratchpad\movecheck.py` and run it from `moth/` after staging (`git add -A`):

```python
# Compares code lines (ignoring blank lines, comments, braces, using/namespace and class lines) between HEAD and the index.
import subprocess, collections, re, sys
def code(rev, files):
    c = collections.Counter()
    for f in files:
        t = subprocess.run(['git', 'show', f'{rev}:moth/{f}'], capture_output=True, text=True, encoding='utf-8').stdout
        for l in t.splitlines():
            s = l.strip()
            if not s or s in '{}' or s.startswith(('//', 'using ', 'namespace ')) or 'partial class' in s: continue
            c[s] += 1
    return c
st = subprocess.run(['git', 'diff', '--cached', '--name-status', '-M', 'HEAD', '--', '.'], capture_output=True, text=True).stdout.splitlines()
old, new = [], []
for l in st:
    p = l.split('\t'); k = p[0][0]
    if k in 'DMR': old.append(p[1].removeprefix('moth/'))
    if k in 'AMR': new.append(p[-1].removeprefix('moth/'))
a, b = code('HEAD', old), code('', new)
print('missing:', dict(a - b)); print('extra:', dict(b - a))
sys.exit(1 if (a - b) or (b - a) else 0)
```

Expected: `missing: {}` and `extra: {}`, exit code 0. (Lines added on purpose, such as `using` lines, are skipped by the filter.)

## Review Focus

1. **A member lands twice or not at all** (easy with overloads such as `DeleteAsync`/`ArchiveAsync`/`TogglePinAsync`/`ToggleFlagAsync`): the class no longer compiles, or worse, behavior silently changes. The move-check step in each task catches it.
2. **Release-only code loses a `using`** (`#if MOTH_DEV` blocks): Debug builds pass and CI fails. Each task builds both configurations.
3. **Comments still point at the old place** (for example "see MainWindow.xaml.cs" or "in CalendarPage.xaml.cs"): a reader is sent to the wrong file. Each task greps for its class's file name and fixes stale mentions.
4. **The calendar's three views, the folder menu and window-size restore stop working after a move.** These are the paths most spread across the split, and no automated test covers them. Each task ends with a Moth Dev smoke check of its own features, using UI Automation.
5. **Generated members** (`[RelayCommand]` makes `XxxCommand`, `[ObservableProperty]` makes properties) are referenced from XAML; if the attribute is left behind, the XAML compile fails. Covered by the build step. The move-check also catches an orphaned attribute line, because attributes count as code lines.

---

### Task 1: Split `MailListViewModel`

**Files** (all in `src/Moth/ViewModels/`):
- Modify: `MailListViewModel.cs` (keeps the constructor and everything not listed below)
- Create: `MailListViewModel.Search.cs`, `MailListViewModel.Reading.cs`, `MailListViewModel.Conversations.cs`, `MailListViewModel.MessageCards.cs`, `MailListViewModel.Actions.cs`, `MailListViewModel.Moving.cs`, `MailListViewModel.Snooze.cs`
- Unchanged: `MailListViewModel.Undo.cs`, `MailListViewModel.OlderMail.cs`

**Interfaces:**
- Consumes: nothing from other tasks.
- Produces: no new members. Every public name stays where callers expect it (one class).

Member placement (move each member with its doc comment and attributes):

| File | Header comment | Members |
|---|---|---|
| `.Search.cs` | `// Searching this folder and the server, and the list filters (Unread, Flagged...).` | `_searchQuery`, `IsSearching`, `_serverResults`, `IsSearchingServer`, `ServerSearchStatus`, `SearchServerAsync`, `CanSearchServer`, `SearchAsync`, `Filter`, `IsFiltered`, `FilterLabel`, `OnFilterChanged` |
| `.Reading.cs` | `// The open message in the reading pane: its text, pictures, light or dark, and marking it read.` | `_bodyLoad`, `_markReadOnLeave`, `IsLoadingBody`, `BodyText`, `BodyHtml`, `ShowHtml`, `ShowText`, `ImagesAllowed`, `MessageTheme`, `SetMessageThemeAsync`, `SetImagesAllowedAsync`, `AttachmentNames`, `HasAttachmentNames`, `ReadingMessage`, `ShowReading`, `BodyLoaded`, `LoadBodyAsync`, `MarkReadLaterAsync` |
| `.Conversations.cs` | `// Conversation view: a message's thread, shown in the list and above the open message.` | `ConversationView`, `ConversationViewChanged`, `ConversationMessages`, `ConversationChanged`, `ShowInConversation`, `RefreshConversationAsync` |
| `.MessageCards.cs` | `// The cards above an open message: Unsubscribe, a meeting invitation, and its attachments (see MailPage.MessageCards.cs).` | `Unsubscribe`, `CanUnsubscribe`, `Invite`, `InviteStatus`, `Attachments`, `UnsubscribeAsync`, `RespondToInviteAsync`, `FindCalendarEventAsync`, `GetAttachmentAsync` |
| `.Actions.cs` | `// Actions on the open message or the selected rows: flag, read, pin, delete, archive, reply, save to a file. Each goes through RunAsync.` | every `ToggleFlagAsync`, `ToggleReadAsync`, every `DeleteAsync`, every `ArchiveAsync`, every `TogglePinAsync`, `SelectedRows`, `Targets`, `ForEachAsync`, `ToggleFlagRowsAsync`, `TogglePinRowsAsync`, `ToggleReadRowsAsync`, `MarkRowsAsync`, `MarkByHandAsync`, `Current`, `_markedByHand`, `SetReadAsync`, `StartComposeAsync`, `SaveMessageToFileAsync`, `TryDelete`, `ArchiveOneAsync`, `Remove`, `RunAsync` |
| `.Moving.cs` | `// Moving and copying: dragging to a folder, Move to / Copy to, Junk and Block sender.` | `DraggedMessages`, `CanMoveTo`, `MoveToFolderAsync`, `FolderOf`, `IsInJunk`, `FolderChoices`, `CopyToFolderAsync`, `JunkAsync`, `BlockSenderAsync` |
| `.Snooze.cs` | `// Snooze and Unsnooze.` | `SnoozeAsync`, `UnsnoozeAsync` |

The main file keeps: `PageSize`, `_listVersion`, `_actionsDone`, `FolderLookup`, `MarksChanged`, `_marks`, `Messages`, `FolderChanged`, `Folder`, `FolderName`, `EmptyText`, `AccountEmail`, `AccountBrush`, `FolderReplaced`, `SelectedMessage`, `HasSelection`, `IsDraftOpen`, `HasNoSelection`, `IsEmpty`, `ErrorMessage`, `HasError`, `LoadFolderAsync`, `NewItem`, `Row`, `FetchAsync`, `FetchSnoozedAsync`, `FetchRawAsync`, `RefreshAsync`, `OnSelectedMessageChanged`. Change its summary to: `/// Drives the message list and reading pane for one folder. Each feature has its own MailListViewModel.<Feature>.cs.`

- [ ] **Step 1:** `git switch develop && git pull && git switch -c moth/split-mail-list`
- [ ] **Step 2:** Move the members per the table, add each file's header comment, and fix the `using` lines in every touched file.
- [ ] **Step 3: Move-check.** `git add -A` then `python <scratchpad>\movecheck.py`. Expected: `missing: {}`, `extra: {}`.
- [ ] **Step 4: Build both configurations** (commands in Global Constraints). Expected: `0 Warning(s)`, `0 Error(s)` for each.
- [ ] **Step 5: Tests.** `dotnet test tests/Moth.Core.Tests`. Expected: `Passed: 557, Failed: 0`.
- [ ] **Step 6: Stale mentions.** `grep -rn "MailListViewModel.cs" src docs README.md`. Expected: no hits that describe a member that has moved (fix any you find).
- [ ] **Step 7: Smoke in Moth Dev.** `.\scripts\run-app.ps1`, then with UI Automation: open Inbox; select a message (the body shows); open a conversation row (its messages show); type in search and submit (results show); flag and unflag a message (the flag icon toggles); press Delete, then Ctrl+Z (the message comes back). Close Moth Dev.
- [ ] **Step 8: Commit, PR, merge.** Commit message `Split MailListViewModel by feature`, ending with the Co-Authored-By line. Open the PR to `develop`, wait for CI, then merge.

### Task 2: Split `MainWindow`

**Files** (all in `src/Moth/`):
- Modify: `MainWindow.xaml.cs`
- Create: `MainWindow.Launch.cs`, `MainWindow.WindowSize.cs`, `MainWindow.Shortcuts.cs`, `MainWindow.Navigation.cs`, `MainWindow.Search.cs`, `MainWindow.Folders.cs`
- Unchanged: `MainWindow.Transfer.cs`

**Interfaces:**
- Consumes: Task 1 merged (start from the new `develop`).
- Produces: nothing new.

| File | Header comment | Members |
|---|---|---|
| `.Launch.cs` | `// How Moth opens: the start page, and starts from a notification, Share, the jump list or a link to a message.` | `_openedForSomething`, `OpenStartPage`, `HandleLaunchArgumentsAsync`, `OpenSharesAsync`, `OpenMessageAsync` |
| `.WindowSize.cs` | `// The window's size, and whether it's maximized, saved and restored, and the folder pane folding away in narrow windows.` | `MinWidth`, `DefaultWidth`, `Scale`, `GetDpiForWindow`, `RestoreWindowSize`, `SaveWindowSize`, `RootGrid_SizeChanged`, `_switchingPaneMode`, `NavView_PaneChanged` |
| `.Shortcuts.cs` | `// Keyboard shortcuts for the whole window (Settings > Keyboard lists them).` | `AddShortcuts` |
| `.Navigation.cs` | `// Moving between Mail, Calendar, People, Tasks, Packages and Settings, and keeping the menu in step.` | `NewMail_Click`, `NewMail`, `ShowMail`, `IsOnSettings`, `IsOnCalendar`, `IsOnPackages`, `IsOnPeople`, `IsOnTasks`, `ShowOpenPage`, `SyncNavigationWithViewModel`, `AppTitleBar_PaneToggleRequested`, `NavView_SelectionChanged`, `Calendar_Click`, `ShowCalendar`, `Packages_Click`, `ShowPackages`, `OpenMessageFromPackagesAsync`, `OpenMessageFromPageAsync`, `People_Click`, `ShowPeople`, `ShowPersonAsync`, `Tasks_Click`, `ShowTasks`, `ShowSettings`, `OpenReadingButtonSettings` |
| `.Search.cs` | `// The search box in the title bar: mail search with hints, or finding a setting.` | `ShowSearchKind`, `SearchBox_TextChanged`, `SearchHints`, `SearchBox_GotFocus`, `ShowSearchHints`, `UseSearchHint`, `SearchBox_QuerySubmitted`, `SearchMailAsync` |
| `.Folders.cs` | `// The folder pane: dragging folders, and the folder menu (move, mark read, empty, new, rename, delete).` | `_draggedFolder`, `Folder_DragStarting`, `Folder_DragOver`, `Folder_Drop`, `AccountHeader_DragOver`, `AccountHeader_Drop`, `AcceptIf`, `MoveFolder_Click`, `FolderPath`, `MoveFolderAsync`, `MarkFolderRead_Click`, `EmptyFolder_Click`, `NewTopFolder_Click`, `NewFolderBeside_Click`, `NewSubfolder_Click`, `NewFolderAsync`, `RenameFolder_Click`, `DeleteFolder_Click`, `RunFolderActionAsync`, `AskNameAsync` |

The main file keeps the constructor, `ViewModel`, `Outbox`, `_outboxFlushed`, `_settings`, `AppWindow_Closing`, loading (`_loadStarted`, `_accountsLoaded`, `EnsureLoaded`, `LoadAsync`, `RootGrid_Loaded`), the Outbox bar (`UndoSend_Click`, `OutboxSendNow_Click`, `OutboxEdit_Click`), errors and dialogs shared by several files (`CanShowError`, `ShowError`, `_showingError`, `SyncErrorBar_Closed`, `SignInAgain_Click`, `ShowAddAccountDialogAsync`, `Describe`, `ShowMessageAsync`). Give the class a summary: `/// Moth's main window. Each feature has its own MainWindow.<Feature>.cs.`

- [ ] **Step 1:** `git switch develop && git pull && git switch -c moth/split-main-window`
- [ ] **Step 2:** Move the members per the table, with header comments and `using` lines. The `GetDpiForWindow` import keeps its attribute and stays `static extern`/`partial`, exactly as it is.
- [ ] **Step 3: Move-check.** Expected: `missing: {}`, `extra: {}`.
- [ ] **Step 4: Build both configurations.** Expected: 0 warnings, 0 errors each.
- [ ] **Step 5: Tests.** Expected: `Passed: 557`.
- [ ] **Step 6: Stale mentions.** `grep -rn "MainWindow.xaml.cs" src docs README.md`. Fix mentions of moved members.
- [ ] **Step 7: Smoke in Moth Dev.**
  - With UI Automation: switch to Calendar, People, Tasks, Packages, Settings and back to Mail (each page shows); type a word in the title-bar search and submit (mail results); type "dark" while on Settings (a setting match shows).
  - Open a folder's menu and choose New subfolder, then Cancel (the dialog opens and closes).
  - Resize the window, close Moth Dev, start it again: the window comes back at the new size.
  - Close Moth Dev.
- [ ] **Step 8: Commit, PR, merge.** Commit message `Split MainWindow by feature`.

### Task 3: Split `CalendarPage`

**Files** (all in `src/Moth/Views/`):
- Modify: `CalendarPage.xaml.cs`
- Create: `CalendarPage.Views.cs`, `CalendarPage.Month.cs`, `CalendarPage.Week.cs`, `CalendarPage.Agenda.cs`, `CalendarPage.Events.cs`

**Interfaces:**
- Consumes: Task 2 merged.
- Produces: nothing new.

| File | Header comment | Members |
|---|---|---|
| `.Views.cs` | `// Picking and laying out the view (month, week, agenda) for the page's size, and helpers every view uses.` | `_view`, `_lines`, `_showChipTimes`, `ViewHost_SizeChanged`, `UpdateView`, `ShowView`, `UpdateViewMenu`, `SetViewItem`, `ViewItem_Click`, `Page_SizeChanged`, `ShowDayPanel`, `RenderDays`, `ThemeBrush`, `TimeOnDay`, `AgendaTimes`, `IsSelected` |
| `.Month.cs` | `// Month view: the grid of days, their event chips, bars for events that span days, and dots in small windows.` | `_cells`, `BuildGridSkeleton`, `DayNumberHeight`, `ChipHeight`, `ChipSpacing`, `CellPaddingLeft`, `CellPaddingTop`, `_bars`, `RenderMonth`, `DayNumber`, `MaxDots`, `DotsRow`, `MakeChip`, `AddBar`, `FirstDayOf`, `LastDayOf`, `Cell_Click`, `Cell_DoubleTapped` |
| `.Week.cs` | `// Week view.` | `RenderWeek`, `EventCard` |
| `.Agenda.cs` | `// Agenda view: the coming days as a list.` | `_agendaScrolledTo`, `RenderAgenda`, `AgendaRow` |
| `.Events.cs` | `// One event: selecting, adding, editing, deleting, answering an invitation, and a calendar's color.` | `SelectEventAsync`, `NewEvent_Click`, `NewEventAsync`, `Edit_Click`, `ConfirmDelete_Click`, `Accept_Click`, `Maybe_Click`, `Decline_Click`, `RespondAsync`, `CalendarColor_Click` |

The main file keeps `_settings`, the constructor, `_drawnTheme`, `Redraw`, `ViewModel`, `OnNavigatedTo`, `OnNavigatedFrom`, `ViewModel_DaysChanged`, `ViewModel_PropertyChanged`, `Today_Click`, `ClosePanel_Click`, `Connect_Click`, `ErrorBar_Closed`, `AutomationPropertiesHelper`. Add `Each view has its own CalendarPage.<View>.cs.` to the class summary.

- [ ] **Step 1:** `git switch develop && git pull && git switch -c moth/split-calendar-page`
- [ ] **Step 2:** Move the members per the table, with header comments and `using` lines. `AutomationPropertiesHelper` is a nested type: it stays in the main file.
- [ ] **Step 3: Move-check.** Expected: `missing: {}`, `extra: {}`.
- [ ] **Step 4: Build both configurations.** Expected: 0 warnings, 0 errors each.
- [ ] **Step 5: Tests.** Expected: `Passed: 557`.
- [ ] **Step 6: Stale mentions.** `grep -rn "CalendarPage.xaml.cs" src docs README.md`. Fix mentions of moved members.
- [ ] **Step 7: Smoke in Moth Dev.**
  - With UI Automation, open Calendar and switch to Month, then Week, then Agenda (each shows days and events).
  - Click a day in Month (the day panel opens) and press Today.
  - Open New event, then Cancel.
  - Make the window narrow, then wide again (Month redraws both times and still shows every day).
  - Close Moth Dev.
- [ ] **Step 8: Commit, PR, merge.** Commit message `Split CalendarPage by view`.
- [ ] **Step 9: Install.** From an up-to-date `develop`: `powershell -ExecutionPolicy Bypass -File .\scripts\build-installer.ps1 -Install`. Expected: `Moth <version> is installed.`
