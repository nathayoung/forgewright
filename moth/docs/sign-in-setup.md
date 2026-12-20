# Setting up "Sign in with Microsoft" and "Sign in with Google"

Microsoft and Google only let an app ask for access to someone's mailbox if the app is registered
with them. Registering gives you an **ID** for Moth (like a username for the app). You do this once;
it's free, and it takes about 10 minutes for each.

At the end you put the IDs in a small file, `src/WinUIMail/oauth-clients.json`, and rebuild.

## Is it OK that these IDs end up inside the app?

Yes. Desktop apps can't keep secrets: anything in the app can be read by anyone who has a copy.
Microsoft and Google know this, so for desktop apps the ID only says *which app* is asking. It
doesn't grant access by itself; every user still signs in and approves access to their own mailbox.
Google even calls one value a "client secret", but says that for desktop apps it is not treated as
secret.

The file is kept out of git anyway (it's in `.gitignore`), for two reasons: GitHub's secret
scanner would flag Google's "client secret", and anyone else who builds this code should register
their own app rather than use yours. Think of it like a `.env` file in a Python project.

## 1. Microsoft (Outlook.com, Hotmail, MSN, Live, Microsoft 365)

**You need an Azure directory first.** Since June 2024, Microsoft only lets you register apps
inside a "directory" (an Entra tenant), and a plain personal Microsoft account doesn't have one.
The easiest way to get one is a free Azure account at <https://azure.microsoft.com/free>. It asks
for a card to confirm who you are; registering an app costs nothing. If you already have a work
or developer Azure account, you can use that instead.

Then:

1. Go to <https://entra.microsoft.com> and sign in with that Azure account.
2. In the left menu: **Entra ID** > **App registrations** > **New registration**.
3. Fill in:
   - **Name**: `Moth`
   - **Supported account types**: *Accounts in any organizational directory and personal Microsoft
     accounts* (this is what lets your MSN/Outlook.com address sign in).
   - **Redirect URI**: leave empty for now.
   - Click **Register**.
4. On the page that opens, copy the **Application (client) ID**. That's your Microsoft ID.
5. Left menu: **Authentication** > **Add a platform** > **Mobile and desktop applications**.
   In **Custom redirect URIs**, paste this, with your ID in place of `YOUR_ID`:

   ```
   ms-appx-web://microsoft.aad.brokerplugin/YOUR_ID
   ```

   Click **Configure**. (This lets Moth use the Windows 11 account picker for sign-in.)
6. Left menu: **API permissions** > **Add a permission** > **Microsoft Graph** > **Delegated
   permissions**. Search for and tick **IMAP.AccessAsUser.All** and **SMTP.Send**, then click
   **Add permissions**. (Moth asks for these when you sign in; listing them here shows them on the
   consent screen.)

That's it for Microsoft.

> **Note on sending from a new Outlook.com mailbox:** Microsoft turns off sending from other mail
> apps for some newly created Outlook.com mailboxes. If sending fails with a message about that,
> reading mail still works; send from outlook.com for now.

## 2. Google (Gmail)

1. Go to <https://console.cloud.google.com> and sign in with your Google account.
2. At the top, click the project picker > **New project**. Name it `Moth` and click **Create**.
   Make sure the new project is selected at the top.
3. Search bar: type **Gmail API**, open it, click **Enable**. Then do the same for
   **Google Calendar API** (for Moth's calendar).
4. Search bar: type **Google Auth Platform**, open it, and click **Get started**:
   - **App name**: `Moth`; **User support email**: your Gmail address.
   - **Audience**: **External**.
   - **Contact information**: your Gmail address.
   - Agree to the policy and click **Create**.
5. Left menu: **Audience** > under **Test users**, click **Add users** and add your own Gmail
   address (and anyone else who will use your copy of Moth, up to 100).
6. Left menu: **Data Access** > **Add or remove scopes**. In **Manually add scopes**, paste these
   two lines and click **Add to table**, then **Update**, then **Save**:

   ```
   https://mail.google.com/
   https://www.googleapis.com/auth/calendar
   ```
7. Left menu: **Clients** > **Create client**:
   - **Application type**: **Desktop app**; **Name**: `Moth`.
   - Click **Create**. Copy the **Client ID** and the **Client secret** now (or click
     **Download JSON**): Google may not show the secret again.

### The 7-day catch

While the Google app is in **Testing** (the default), Google makes you sign in again every 7 days.
Moth shows a message when that happens; choose **Add account** > **Sign in with Google** with the
same address to renew it.

To stop that, go to **Audience** and click **Publish app**. You don't need Google's review for
yourself and up to 100 people. The only difference: the sign-in page shows a "Google hasn't
verified this app" warning. Click **Advanced** > **Go to Moth (unsafe)**; it's your own app.
Google's full review is only needed if you ever want to offer Moth to the public.

## 3. Put the IDs in Moth

1. In `src/WinUIMail/`, copy `oauth-clients.sample.json` to `oauth-clients.json`.
2. Replace the three `<...>` values with your IDs:

   ```json
   {
     "microsoft": { "clientId": "00000000-0000-0000-0000-000000000000" },
     "google": {
       "clientId": "1234567890-abc.apps.googleusercontent.com",
       "clientSecret": "GOCSPX-..."
     }
   }
   ```

   You can leave one provider's values as they are; that button just stays greyed out.
3. Build and run Moth again (F5 in VS Code or Visual Studio). **Add account** now has both buttons.

## 4. Calendar (if you set up sign-in before the calendar existed)

Moth's calendar reads your Outlook.com/Microsoft 365 calendar through **Microsoft Graph** and your
Google calendar through the **Google Calendar API**. If you followed steps 1 and 2 before December
20, 2026, add these once (about 5 minutes). You don't need to change `oauth-clients.json`.

**Microsoft** (<https://entra.microsoft.com>, your Moth app registration):

1. **Entra ID** > **App registrations** > **All applications** > **Moth**.
2. **API permissions** > **Add a permission** > **Microsoft Graph** > **Delegated permissions**.
3. Search for **Calendars.ReadWrite**, tick it, click **Add permissions**.

**Google** (<https://console.cloud.google.com>, with the Moth project selected at the top):

1. Search bar: type **Google Calendar API**, open it, click **Enable**.
2. Search bar: **Google Auth Platform** > left menu **Data Access** > **Add or remove scopes**.
3. In **Manually add scopes**, paste `https://www.googleapis.com/auth/calendar`, click
   **Add to table**, then **Update**, then **Save**.

Then in Moth, open **Calendar** (bottom of the left pane). Each account shows a
**Connect calendar** button the first time; click it and allow access on the Microsoft or Google
page that opens. Moth asks once per account. Accounts added with a password (plain IMAP) don't get
a calendar.

Moth keeps a copy of your events from 3 months back to 12 months ahead on your PC, refreshes it
every 10 minutes while open (or when you click **Sync**), and shows them even when you're offline.

## 5. Contacts and tasks

The **People** page syncs your Outlook contacts through **Microsoft Graph** and your Google contacts
through the **Google People API**. The **Tasks** page syncs **Microsoft To Do** and
**Google Tasks** the same way. Both need permissions added once, like the calendar did. Do all of
this in one go (about 5 minutes); you don't need to change `oauth-clients.json`.

**Microsoft** (<https://entra.microsoft.com>, your Moth app registration):

1. **Entra ID** > **App registrations** > **All applications** > **Moth**.
2. **API permissions** > **Add a permission** > **Microsoft Graph** > **Delegated permissions**.
3. Search for **Contacts.ReadWrite** and tick it. Then search for **Tasks.ReadWrite** and tick it.
4. Click **Add permissions**.

**Google** (<https://console.cloud.google.com>, with the Moth project selected at the top):

1. Search bar: type **People API**, open it, click **Enable**.
2. Search bar: type **Google Tasks API**, open it, click **Enable**.
3. Search bar: **Google Auth Platform** > left menu **Data Access** > **Add or remove scopes**.
4. In **Manually add scopes**, paste these two lines, click **Add to table**, then **Update**,
   then **Save**:

   ```
   https://www.googleapis.com/auth/contacts
   https://www.googleapis.com/auth/tasks
   ```

Then in Moth, open **People** (bottom of the left pane, or Ctrl+4). Each account shows a
**Connect contacts** button the first time; click it and allow access on the page that opens.
Moth asks once per account. Accounts added with a password (plain IMAP) have no online address
book; use the **On this PC** address book for those people.

For tasks, open **Tasks** (Ctrl+5) and click **Connect tasks** the same way. Contacts and tasks are
checked every 30 minutes while Moth is open (change it, or turn syncing off, in
**Settings > People** and **Settings > Tasks**).
