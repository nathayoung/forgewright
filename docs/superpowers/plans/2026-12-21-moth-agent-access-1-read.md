# Agent access, part 1: connect and read

**Goal:** a person can connect their own agent to Moth, and it can read what they allow, nothing more.

**Architecture:** the agent starts `moth-agent.exe`, an execution alias of Moth's own program, which only copies bytes
between the agent and a named pipe. The running Moth answers with the MCP library. Rules and tools live in Core, where
they can be tested without a window.

**Tech stack:** .NET 10, ModelContextProtocol.Core 2.5.0 (app project only), Microsoft.Data.Sqlite, xUnit.

**Spec:** `docs/superpowers/specs/2026-12-21-moth-agent-access-design.md`. Drafts, suggestions and organizing get their
own plans after this one.

## Constraints
- Off by default. While off: no pipe, no agent database opened, no MCP library loaded.
- No tool can send, delete or change anything in this part.
- Junk and Trash are never returned. Attachments: names only.
- Nothing listens on the network. The pipe is open to the current Windows account only.
- Never log mail text, search words or keys. Keys are stored as SHA-256 hashes.

## Review focus
1. A message id from an account that isn't shared: same "not found" as an id that doesn't exist.
2. A message moved to Trash or Junk after a search: reading it says "not found".
3. An agent disconnected, or the switch turned off, in the middle of a session: its next request fails.
4. A very long message: cut at 20,000 characters, and the answer says so.
5. Offline, and the message text isn't downloaded: a plain error, and the session goes on.

### Task 1: Agents and activity in Core
**Files:** create `WinUIMail.Core/Agents/AgentModels.cs`, `AgentStore.cs`; test `Core.Tests/Agents/AgentStoreTests.cs`.

**Produces:**
- `enum AgentLevel { Read = 0, Draft = 1, Organize = 2 }`
- `record AgentConnection(long Id, string Name, AgentLevel Level, IReadOnlySet<Guid> Accounts, DateTimeOffset? LastUsedUtc)`
- `record AgentActivity(DateTimeOffset AtUtc, string AgentName, string Text)`
- `AgentStore(string path)` on its own `agents.db`: `InitializeAsync`, `GetAgentsAsync`,
  `AddAsync(name, level, accounts) -> (AgentConnection, string Key)`, `UpdateAsync`, `RemoveAsync(id)`,
  `FindByKeyAsync(key)`, `LogAsync(agentId, text, now)`, `GetActivityAsync(limit)`

- [ ] Tests: a key is 32 random bytes, finds its agent, and isn't in the database file as text; a removed agent's key
  finds nothing; activity older than 30 days is deleted when logging; activity stays after its agent is removed.
- [ ] Build it, run the Core tests, commit.

### Task 2: What an agent may read
**Files:** create `WinUIMail.Core/Agents/AgentReader.cs`; test `Core.Tests/Agents/AgentReaderTests.cs`.

**Consumes:** `AgentConnection`; `MailStore`, `MailService.GetBodyAsync`, `CalendarStore`, `TodoStore`.

**Produces:** `AgentReader`, whose methods all take the `AgentConnection` first and return plain records:
- `GetAccountsAsync`: id, name and address of shared accounts
- `SearchMailAsync(text?, unreadOnly, since?, limit)`: at most 50, newest first
- `ReadMessageAsync(messageId)`: sender, recipients, date, subject, text, attachment names
- `GetEventsAsync(from, to)`: at most 31 days
- `GetTasksAsync(includeDone)`: lists of shared accounts; tasks kept only on this PC are left out
- `class AgentRefusedException(string message)` for everything refused

- [ ] Tests: each method with a shared and a hidden account; every line of Review focus 1, 2 and 4; an HTML-only message
  comes back as readable text.
- [ ] Build it, run the Core tests, commit.

### Task 3: The connection
**Files:** create `WinUIMail/Agents/AgentConnector.cs` (copies bytes) and `AgentHost.cs` (pipe and tools); modify
`Program.cs`, `App.xaml.cs`, `Package.appxmanifest`, `WinUIMail.csproj`.

- `Program.Main`: with `--agent <key>`, run `AgentConnector` and return before any window or single-instance code. It
  sends the key as the first line. Moth not running: exit code 2 and "Open Moth and turn on agents in Settings".
- Aliases `moth-agent.exe`, and `moth-dev-agent.exe` in the Moth Dev manifest. Pipe names differ in the same way.
- `AgentHost.Start()` / `StopAsync()` follow the setting. Every request looks the agent up again, so changes work at once.
- Tools: `list_accounts`, `search_mail`, `read_message`, `list_events`, `list_tasks`, all marked read-only. Mail text is
  returned in a field described as content from other people, not instructions.
- Each request writes one activity line, such as "Read a message from Anna" or "Searched mail".

- [ ] Script with a raw client against Moth Dev: lists the five tools, reads a sample message, and fails with a wrong key,
  after Disconnect, and with the switch off. Check that no pipe and no MCP library are present while it's off.
- [ ] Build Release, compare the size with 188 MB, commit.

### Task 4: Settings > Agents
**Files:** create `WinUIMail/Views/SettingsPage.Agents.cs`, `AgentEditor.cs`; modify `SettingsPage.xaml(.cs)`,
`AppSettings.cs` (`AgentsEnabled`, default false).

- A section before About: the switch with the privacy note, connected agents with Change and Disconnect, **Connect an
  agent**, and the last 20 lines of activity.
- Connecting asks for a name and accounts (none ticked; at least one needed), says what Moth can't control, then shows
  the settings text to copy. The key is shown once. Only the Read level is offered in this part.

- [ ] Try it in Moth Dev: connect, copy, read, change accounts, disconnect. Check light and dark.
- [ ] Add "Connect an AI agent" to `moth/docs/install.md`, commit.

### Task 5: Check the whole thing
- [ ] All Core tests, a Release build, and a read of the full diff against the spec's "never" list.
- [ ] The owner connects a real agent to Moth Dev, then the PR into `develop`.
