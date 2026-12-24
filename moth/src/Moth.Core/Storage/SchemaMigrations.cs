
namespace Moth.Core.Storage;

/// <summary>
/// The mail database's schema scripts, in order (run by <see cref="SqliteDatabase.UpgradeAsync"/>).
/// Never edit a shipped script; append a new one.
/// </summary>
internal static class SchemaMigrations
{
    internal static readonly string[] Scripts =
    [
        // 1: initial schema
        """
        CREATE TABLE accounts (
            id            TEXT PRIMARY KEY,
            display_name  TEXT NOT NULL,
            email         TEXT NOT NULL,
            user_name     TEXT NOT NULL,
            imap_host     TEXT NOT NULL,
            imap_port     INTEGER NOT NULL,
            imap_security INTEGER NOT NULL,
            smtp_host     TEXT NOT NULL,
            smtp_port     INTEGER NOT NULL,
            smtp_security INTEGER NOT NULL,
            created_utc   INTEGER NOT NULL
        );

        CREATE TABLE folders (
            id              INTEGER PRIMARY KEY AUTOINCREMENT,
            account_id      TEXT NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
            full_name       TEXT NOT NULL,
            display_name    TEXT NOT NULL,
            role            INTEGER NOT NULL DEFAULT 0,
            delimiter       TEXT,
            can_select      INTEGER NOT NULL DEFAULT 1,
            uid_validity    INTEGER,
            last_synced_utc INTEGER,
            UNIQUE (account_id, full_name)
        );

        CREATE TABLE messages (
            id              INTEGER PRIMARY KEY AUTOINCREMENT,
            folder_id       INTEGER NOT NULL REFERENCES folders(id) ON DELETE CASCADE,
            uid             INTEGER NOT NULL,
            message_id      TEXT,
            subject         TEXT NOT NULL DEFAULT '',
            from_name       TEXT,
            from_address    TEXT,
            to_list         TEXT NOT NULL DEFAULT '',
            cc_list         TEXT NOT NULL DEFAULT '',
            date_utc        INTEGER NOT NULL,
            flags           INTEGER NOT NULL DEFAULT 0,
            size            INTEGER NOT NULL DEFAULT 0,
            preview         TEXT,
            has_attachments INTEGER NOT NULL DEFAULT 0,
            UNIQUE (folder_id, uid)
        );
        CREATE INDEX ix_messages_folder_date ON messages(folder_id, date_utc DESC);
        CREATE INDEX ix_messages_message_id ON messages(message_id);

        CREATE TABLE message_bodies (
            message_id INTEGER PRIMARY KEY REFERENCES messages(id) ON DELETE CASCADE,
            text_body  TEXT,
            html_body  TEXT
        );

        CREATE TABLE attachments (
            message_id   INTEGER NOT NULL REFERENCES messages(id) ON DELETE CASCADE,
            file_name    TEXT NOT NULL,
            content_type TEXT NOT NULL,
            size         INTEGER NOT NULL
        );
        CREATE INDEX ix_attachments_message ON attachments(message_id);
        """,

        // 2: sign-in method (0 = password, 1 = Microsoft, 2 = Google)
        """
        ALTER TABLE accounts ADD COLUMN auth_method INTEGER NOT NULL DEFAULT 0;
        """,

        // 3: Outbox: mail waiting to go out (undo send, send later, or no connection), kept until sent.
        """
        CREATE TABLE outbox (
            id                  INTEGER PRIMARY KEY AUTOINCREMENT,
            account_id          TEXT NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
            mime                BLOB NOT NULL,
            send_at_utc         INTEGER NOT NULL,
            kind                INTEGER NOT NULL DEFAULT 0,
            original_message_id INTEGER,
            last_error          TEXT,
            created_utc         INTEGER NOT NULL
        );
        CREATE INDEX ix_outbox_send_at ON outbox(send_at_utc);
        """,

        // 4: conversations (reply headers), unsubscribe and invitations in bodies, pin and snooze marks,
        //    rules, and the highest UID of each folder already shown to rules and new-mail alerts.
        """
        ALTER TABLE messages ADD COLUMN in_reply_to TEXT;
        ALTER TABLE messages ADD COLUMN refs TEXT NOT NULL DEFAULT '';
        CREATE INDEX ix_messages_in_reply_to ON messages(in_reply_to);
        ALTER TABLE message_bodies ADD COLUMN unsubscribe TEXT;
        ALTER TABLE message_bodies ADD COLUMN invite TEXT;
        ALTER TABLE folders ADD COLUMN new_mail_uid INTEGER;

        CREATE TABLE message_marks (
            account_id        TEXT NOT NULL REFERENCES accounts(id) ON DELETE CASCADE,
            mark_key          TEXT NOT NULL,
            pinned            INTEGER NOT NULL DEFAULT 0,
            snoozed_until_utc INTEGER,
            woke_utc          INTEGER,
            PRIMARY KEY (account_id, mark_key)
        );

        CREATE TABLE rules (
            id               INTEGER PRIMARY KEY AUTOINCREMENT,
            name             TEXT NOT NULL DEFAULT '',
            enabled          INTEGER NOT NULL DEFAULT 1,
            account_id       TEXT REFERENCES accounts(id) ON DELETE CASCADE,
            from_contains    TEXT,
            to_contains      TEXT,
            subject_contains TEXT,
            move_to_folder   TEXT,
            mark_read        INTEGER NOT NULL DEFAULT 0,
            flag             INTEGER NOT NULL DEFAULT 0,
            delete_message   INTEGER NOT NULL DEFAULT 0,
            stop_after       INTEGER NOT NULL DEFAULT 0,
            sort_order       INTEGER NOT NULL DEFAULT 0
        );
        """,

        // 5: messages whose remote pictures the person allowed
        """
        ALTER TABLE message_marks ADD COLUMN show_images INTEGER NOT NULL DEFAULT 0;
        """,

        // 6: messages switched to light or dark by themselves (MessageTheme)
        """
        ALTER TABLE message_marks ADD COLUMN theme INTEGER NOT NULL DEFAULT 0;
        """,

        // 7: what the server said about each folder at its last sync, to leave unchanged folders alone
        """
        ALTER TABLE folders ADD COLUMN remote_state TEXT;
        """,
    ];

    public static int LatestVersion => Scripts.Length;
}
