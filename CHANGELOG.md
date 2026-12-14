# Changelog

All notable user-facing changes to OpenWish are documented here.

## [Unreleased]

## [0.28.0] - 2026-12-14

### Added

- Operator console at **Administration** (`/admin`) for administrators:
  version and database migration status, email configuration and a test
  message, account list with search and administrator management, backup
  guidance, and the registration mode.
- Registration modes: open (default, unchanged), invite-only (pending friend
  or event invitations), or closed. Existing accounts and guest event access
  work in every mode.
- The first account on a new server becomes its administrator.
  `OpenWishSettings__Administrators__N` names administrators by confirmed
  email, which is how existing servers get one after upgrading.

## [0.27.4] - 2026-12-13

### Changed

- OpenWish no longer ships the unused browser WebAssembly runtime or the
  internal HTTP API behind it. Pages use the same server connection as before,
  and every wishlist, event, and friend action is checked where its data is
  saved. Calendar downloads, guest event links, public wishlist links, data
  export and import, and the connected-app API keep their addresses.

## [0.27.3] - 2026-12-12

### Fixed

- Google sign-in and remembered password sign-ins now last up to 30 days
  between visits. Hosts can keep sign-ins across deployments with a private
  Data Protection key volume.

## [0.27.2] - 2026-12-12

### Fixed

- A stalled SMTP server no longer holds up later confirmation and password
  reset emails. OpenWish cancels a delivery that takes longer than one minute,
  or that is still running when the server shuts down, and closes its
  connection before sending the next email.

## [0.27.1] - 2026-12-12

### Changed

- Compact headers, cards, forms, and badges leave more space for gift ideas
  and events. Wishlist actions and tabs fit longer Ukrainian labels on phones.

## [0.27.0] - 2026-12-12

### Added

- Gift prices, event budgets, and gift exchange budgets each have a currency
  from the ISO 4217 list, chosen next to the amount. Amounts follow the
  currency's decimal places, product capture keeps a store's currency, and
  connected apps can send `priceCurrency`.
- Self-hosted instances can set `OpenWishSettings__DefaultCurrency` for new
  prices and budgets.

### Changed

- Gift Plan groups totals by currency and compares gifts only with budgets in
  the same currency. CSV exports include currency codes.
- Existing prices and budgets keep their amounts and are recorded as USD.

## [0.26.0] - 2026-12-12

### Added

- Wishlists can be shared by public link. People with the link can see the
  list's shareable gift ideas without an account; private ideas, comments, and
  the owner's account details stay hidden. Owners can copy, preview, or replace
  the link, and turning sharing off stops the old link immediately.
- Owners can let guests reserve gifts and, separately, mark them as bought.
  Guests manage their reservations from the same browser, other shoppers see an
  optional first name or nickname, and the list owner never sees who reserved
  what. Shopping status stays hidden until a shopper chooses to show it.

### Changed

- Wishlist owners can no longer reserve gifts on their own lists.

## [0.25.3] - 2026-12-12

### Security

- Each network address (or IPv6 /64 network) can trigger at most 5
  confirmation, email change, and password reset emails an hour, so one
  visitor can no longer use the server-wide limit and stop these emails for
  everyone else.
- When a limit is reached, the page now says to try again later instead of
  claiming an email was sent. The message is the same whether or not the
  address has an account.
- The server-wide limit rises from 30 to 200 account emails an hour. Both
  limits can be changed with `OpenWishSettings__AccountEmails__HourlyLimit`
  and `OpenWishSettings__AccountEmails__HourlyLimitPerSource`.
- OpenWish logs a warning when the server-wide limit stops account emails.

## [0.25.2] - 2026-12-10

### Security

- Signing in with an external provider such as Google no longer links to an
  existing account whose email was never confirmed. Previously, someone could
  register your address with a password, wait for you to sign in with Google,
  and then use their password to open your account. Now, when the provider
  verified the address, OpenWish removes the unconfirmed account's password,
  other sign-in methods, two-factor settings, and friendships formed before
  confirmation, signs out any sessions, confirms the address, and then links
  the provider. This also cleans up unconfirmed accounts that earlier releases
  had already linked.
- External sign-ins link to an existing account only when the provider reports
  that it verified the email address. Google counts as proof only for Gmail
  addresses and Google Workspace accounts on their own domain, because other
  addresses may have changed hands since Google verified them. Otherwise the
  sign-in, including a repeat sign-in, looks like a new sign-up and never
  reveals whether the address is registered.

## [0.25.1] - 2026-12-10

### Security

- Confirmation, email change, and password reset emails are limited per
  address and per server, and repeated sign-up, password reset, and confirmation requests from
  one network address are slowed down.
- Creating an account with an address that is already registered shows the
  same "Check your email" screen as a new address, and the confirmation and
  password reset screens respond the same way for every address. Account
  emails are sent in the background so response times don't reveal whether an
  address has an account.

## [0.25.0] - 2026-12-05

### Added

- The theme setting in the account menu is a **Light / Dark / System**
  choice. **System** follows your device's light or dark setting and switches
  live when it changes. New visitors start on System; an existing Light or
  Dark choice is kept.

### Improved

- A new OpenWish icon: a clean gift shape instead of a small gift inside a
  dark square. It is used for the sidebar, browser tabs, bookmarks, installed
  app icons, and the README, and stays legible on light and dark browser
  themes. Raster sizes are generated from the SVG with
  `scripts/generate-icons.sh`.
- README screenshots were refreshed to show the current design, including the
  account menu, Events tabs, and Integrations opening on MCP.

## [0.24.1] - 2026-12-05

### Improved

- Adding an idea uses one split button. It defaults to **Add and add another**
  so you can keep going; the arrow beside it offers **Add item**. Whichever you
  choose becomes the default the next time you add, on the Add an item page
  and in the wishlist dialog. Escape or a click outside closes its menu.
- The account menu shows your name with your email underneath, shortened when
  it is long, and the sidebar no longer scrolls sideways for long addresses.
  The language confirm button appears only after you choose a different
  language.

## [0.24.0] - 2026-12-05

### Added

- OpenWish is available in Ukrainian. Choose **Українська** from the language
  setting; the first visit follows the browser language, and the choice is
  remembered in that browser. Invitations, account emails, and gift-exchange
  updates use the sender's language.

### Improved

- The sidebar ends with **What's new** and one account button. It opens a
  compact menu with Account settings, Language, a Dark theme switch, and Log
  out; signed-out visitors see it as **Settings** with language and theme.
  Escape or a click outside closes it.
- The version number and GitHub link moved to the What's new page header.
- Events splits into **Upcoming** and **Past** tabs with counts. It opens on
  Upcoming, and the Past tab has its own link (`?tab=past`).
- Integrations opens on the MCP section for connecting an AI assistant;
  Connected apps remains available from the section menu, and existing links
  to either section keep working.
- Switching languages reloads the current page without resending an account
  form, and a failed language save on an invitation page still lets you
  continue as a guest.

### Fixed

- Comments, reservations, and the activity feed follow each idea's
  visibility: private ideas stay private and surprise ideas stay hidden from
  the recipient. Shoppers can still release their own reservations after
  their access changes.

## [0.23.0] - 2026-12-03

### Added

- Gift-exchange organizers can pick a past exchange under Manage draw > Past
  matches so nobody draws the same person again, or allow repeats, any time
  before the draw.
- Run it again avoids this exchange's matches by default.

### Improved

- Exchange setup marks the invite step done once anyone is invited, and the
  wishlist steps follow the draw.
- Section menus stay in view while scrolling on wide screens.

## [0.22.1] - 2026-12-03

### Fixed

- Changing an event's date in the editor saves the selected day and keeps the
  event's existing time of day.
- The published web image runs on ARM64 as well as x64 servers.

### Changed

- Server-side model conversion uses typed converters instead of AutoMapper,
  with no visible change.

## [0.22.0] - 2026-11-23

### Added

- Wishlist owners can archive lists from Wishlists > Archive. Archived lists
  are hidden from friends, contributors, event participants, and connected
  apps, and restoring a list brings back its sharing permissions.
- Deleting a wishlist or event previews the gift ideas you can see before you
  confirm. Deleting an event keeps its linked wishlists and ideas with their
  owners.

### Improved

- Integrations uses the standard page layout, with Connected apps first and a
  separate MCP section for AI assistant setup.
- The navigation uses the same gift mark as the favicon.

### Fixed

- **Cancel reservation** stays legible on hover in light and dark themes.

## [0.21.3] - 2026-11-22

### Changed

- Interactive pages use a live server connection, the fastest mode in a
  benchmark of every page on desktop and simulated mobile, and no longer
  download the browser WebAssembly runtime in the background.

### Fixed

- Reordering ideas, reservations, comments, invitations, friend requests, and
  gift exchange rules use public identifiers, so they work wherever a page
  runs.
- Event management and invitations no longer flash a loading state as the page
  becomes interactive.
- If adding or deleting a comment makes its idea stop matching the active
  wishlist filters, OpenWish explains why it disappeared, offers **Show all
  ideas**, and keeps keyboard focus on the page.

## [0.21.2] - 2026-11-22

### Fixed

- Private wishlists attached to an event stay private. Event members see only
  the event's shared lists, matching the event page and the list's settings.
  A private group-gift list can no longer be found or edited by event members
  unless the owner shares it with them.
- Wishlist pages no longer send commenters' email addresses to the browser,
  including accounts whose username is their email.
- Comment counts, badges, and the "Has comments" filter update as soon as a
  comment is added or deleted.
- The notifications panel no longer slides under the sidebar on narrow tablets.
- Opening the replace recovery codes or turn off two-factor pages when
  two-factor authentication is off returns you to its settings with a message
  instead of an error page.

## [0.21.1] - 2026-11-22

### Added

- Install OpenWish from your phone's Home Screen, with Safari steps where
  needed. **Not now** hides the reminder in that browser, and installation
  stays available from Account settings > Install as app.

### Improved

- Thirty polish passes across every core journey, with phones first: wishlists
  and the add-idea form fit a 390px screen, gift-exchange organizers see the
  next step first, and account, friends, and connected-app pages share one
  layout.
- Every page is checked automatically on phone and desktop, in light and dark
  themes.
- Friends, gift exchanges, event and wishlist settings, and account settings
  now use the same section menu. Each task opens separately, and the menu
  moves above the content on smaller screens. Running an event again is
  offered only after its event day has passed.
- The navigation follows light and dark themes, and browser shortcuts use the
  OpenWish name and ribbon icon, including a multi-size favicon.
- Google and other configured sign-in providers appear above the email form on
  sign-in and registration.

### Fixed

- Download CSV buttons for wishlists, the gift plan, and events stay disabled
  until the page is ready, so an early click is no longer silently ignored.

## [0.21.0] - 2026-11-21

### Added

- Download a wishlist as a CSV from its page. It lists the ideas the viewer can
  see and never includes reservations or comments.
- Download your gift plan as a CSV, with each gift's price, budget, and status.
- Download your events as a CSV, without emails or draw results.
- Download every list you own as a JSON file from Account > Personal data.
- Import an exported JSON file as new, private lists. Existing lists are never
  replaced, and only web links are kept.

## [0.20.2] - 2026-11-20

### Improved

- Sent friend requests and invitations wrap long emails and have full-size
  buttons on phones.
- Friends and friend requests show readable loading text without the page jumping.
- "Friend removed" appears above the friend list, where you are looking.
- Sending invitations or a request to a suggested person says where to follow it
  (Sent requests).

## [0.20.1] - 2026-11-19

### Improved

- The sharing page labels friends who see a list through a circle ("via Book club").
- Event invitations show how many circle members are still to invite.
- A circle's shared lists link to their sharing page.
- Choosing a circle on Friends offers a link to its lists.
- An empty circle on Friends' wishlists explains why nothing appears.

### Fixed

- Removing a friend who only sees a list through a circle no longer says access
  was removed; it explains how to end their access.

## [0.20.0] - 2026-11-18

### Added

- "Add and add another" on the full-page Add an item form, with a confirmation.
- A note when a new idea has the same name or link as one already on the list.

### Improved

- A product link fills an empty "Where to buy" with the store name.
- The wishlist confirms an idea added from the add page.
- The Friends' wishlists search clear button says "Clear".

## [0.19.0] - 2026-11-17

### Added

- Circles: group friends (for example Family or Book club) on the Friends page.
- Filter the friend list by circle and see circle badges on each friend.
- Share a friends-only wishlist with a whole circle, including people who join
  later; access is withdrawn when they leave or sharing stops.
- Invite a whole circle to an event in one step.
- Open a circle's lists from Friends' wishlists with a circle filter.

### Changed

- OpenWish runs on .NET 11 and ASP.NET Core 11. Wishlist grid and list buttons
  stay disabled until the page is ready.

## [0.18.1] - 2026-11-16

### Improved

- The gift plan summary uses two columns on phones.
- Events and exchange matches without a budget say "No budget set".
- "My reserved items", "My wishlists", and "Friends' wishlists" use sentence case.
- The wishlist next to "Share wishlist" on an event is labeled "Not shared yet".

## [0.18.0] - 2026-11-15

### Added

- Mark bought gifts as wrapped on your gift plan; the summary shows how many
  are bought and wrapped.
- Archive an old idea from "Still want these?" instead of deleting it, and
  restore it later from the "Archived" section of your list.
- OpenWish shows a friendly offline page when you open it without a connection.
- Download friends' birthdays as a yearly-repeating calendar file from the
  dashboard.
- The birthday card says how many gifts you still need to buy for that friend
  and links to your gift plan.

## [0.17.0] - 2026-11-10

### Improved

- Notifications are marked read only when you choose: use the new check button
  on a notification, open it with "View", or use "Mark all as read". Hovering
  or touching a notification while scrolling no longer marks it read.
- Notification times read "5 min ago" or "1 day ago", with the exact time shown
  on hover.
- After you accept or decline an invitation from a notification, it keeps showing what
  you chose instead of offering the buttons again.
- "Show more" loads older notifications instead of stopping at 20.
- Notification buttons are easier to tap on phones, and unread notifications
  are announced to screen readers.
- Event details use a consistent type scale, wrap long names, and keep
  secondary invitation actions tucked away until needed.
- Invitation status filters use one compact control that adapts to smaller
  screens.

## [0.16.0] - 2026-11-10

### Improved

- Invitations are part of the event page: a new event opens with the invitation
  box at the top, and the "Invite people" step moves you to it.
- Sending several invitations shows a progress bar and which address is being
  sent.
- Invitation, guest-access, name-draw, and reminder emails use a branded,
  responsive layout that matches the app.
- A friend's or shared wishlist shows the owner's name under its title.
- Wishlist and event cards drop the separate "Open" row; the card and its title
  open it.
- "Run it again" is offered only for past events or after names are drawn.

### Added

- Organizers can mark a pending invitation as accepted, including email-only
  invitees, so unresponsive relatives don't block the name draw.
- Gift-exchange invitees choose to join with an account or continue without
  one, from the email, the invitation page, or the sign-up and sign-in pages.
  The organizer's all-or-nothing guest setting is replaced by this choice.

## [0.15.0] - 2026-11-09

### Added

- Organizers can turn on **Allow guests without an account**. Invited guests
  accept through a private email link and see only their own match; the
  organizer can resend or revoke that access.
- **Let each person unwrap their match** shows each participant a gift box to
  open before their drawn name appears. Opening is remembered across devices.

### Improved

- Reserving or releasing a gift updates its panel in place, without a spinner
  flash, and offers a "View my gift plan" link after you reserve.
- Comments no longer reload (losing your cursor) when the list refreshes.
- Press Ctrl+Enter or Cmd+Enter to send a comment; comments are trimmed, use
  friendlier dates, and return focus to the comment box after sending.
- The owner's gift hints load once per list rather than on every refresh.
- Registration has visible labels, specific validation, a **Show passwords**
  option, and keeps invitation context.
- Wishlist filters, event type choices, and idea forms take less scrolling.
- Revealed exchanges show safe account handles instead of "Invited guest", and
  event wishlists use compact participant rows.

## [0.14.0] - 2026-11-08

### Added

- Connected-app consent offers all current and future owned wishlists (off by
  default) and managing existing ideas in allowed lists (on for new consent).
  Both permissions can be changed from Integrations. Existing connections
  retain their earlier access, and gift-coordination details remain private.

### Improved

- Accepting or declining an event invitation shows one accurate message.
- The Accept button shows progress and moves focus to "Continue" after joining.
- Mismatched and declined invitations offer a clear route back to events.
- Participants without a shared wishlist are reminded to add one after the
  exchange draw.
- Friends page: waiting friend requests come first and are counted in
  their heading.
- Email invitations, including to people not yet on OpenWish, appear in Sent
  requests straight away and can be resent or canceled there.
- Empty friends and requests lists explain what to do next.
- After connecting in person, focus moves to "View their lists", which opens
  that friend's lists, even for accounts without a public display name.
- Integrations is reachable from the main navigation and account settings,
  explains how to build an app, links to `llms.txt`, and shows whether MCP is
  enabled. Copy the MCP address to connect an AI assistant.
- Connections show a compact summary; **Adjust lists** opens a searchable list
  picker with a **Selected only** filter.
- Click or tap anywhere on a wishlist or event card to open it; overflow menus
  stay separate, and event setup shortcuts stay on the current event.
- Family invitees keep their invitation through registration, email
  confirmation, and sign-in. Event wishlists start as "My gift ideas" and are
  shared with event participants only.

## [0.13.0] - 2026-11-06

### Added

- Connect operator-registered apps through individual consent and choose exactly
  which wishlists they can use, or create a private default list.
- App-added ideas show their source and explain sync when edited.
- Manage list permissions and disconnect apps from account settings without
  deleting their ideas.
- Optional MCP server at `/mcp` lets people connect AI assistants such as
  Claude, ChatGPT, and GitHub Copilot through the same consent screen, with
  self-registration, PKCE, and rotating refresh tokens.

### Fixed

- Old consent codes cannot restore disconnected apps or removed list access.
- Concurrent connection attempts and code replays cannot bypass revocation.
- Editing JSON-loaded ideas preserves their identity and provenance rather
  than treating them as new items; list rendering uses public identities.
- Moving an idea off a shared list no longer exposes its later changes in the
  old list's activity or friends' feed.

## [0.12.0] - 2026-11-05

### Added

- Search "My gift plan" by gift, person, list, or occasion.
- An "Over budget" filter on the gift plan when any gift exceeds its occasion's
  budget.
- Each person on the gift plan shows "X of Y bought" with a progress bar.
- "Copy list" on a person copies just their gifts still to buy.
- "Print" gives a clean paper copy of the gift plan.

## [0.11.0] - 2026-11-04

### Added

- On "My gift plan", "Copy shopping list" copies what is still to buy, by
  person, with prices and store links.
- "Release" on a planned gift asks you to confirm, naming the gift, and then frees
  the reservation without leaving the page; received gifts can't be released.
- A "Still to buy" filter hides gifts you have already bought.

### Improved

- People are ordered by their soonest occasion, with how soon it is.
- Gifts priced above an occasion's budget are flagged. Budgets and dates show
  only for events you belong to.

## [0.10.0] - 2026-11-03

### Added

- "Add to calendar" on an event downloads an all-day calendar entry with the
  event link.
- The dashboard reminds organizers to draw names for an exchange within two
  weeks, and everyone about an occasion within a week.
- "Copy as text" on a wishlist copies its ideas, prices, and links as a plain
  message you can paste anywhere.
- "Print" on a wishlist prints just the list, without navigation or controls.

### Improved

- Event cards and the event page show how soon the occasion is ("In 5 days",
  "Tomorrow", "Past event").

## [0.9.0] - 2026-11-02

### Added

- "Add and add another" in the Add item dialog saves an idea and readies the
  form, with focus on the product link, for the next one.

### Improved

- Confirmations stay in view after actions far down a long list and clear
  themselves after a few seconds; errors remain until dismissed.
- Adding or editing an idea that a search or filter hides now says so and
  offers "Show all ideas".
- "Copy link" copies the plain wishlist address and the button confirms with
  "Link copied".
- Searching a wishlist ignores leading and trailing spaces, and Escape
  clears the search.

## [0.8.0] - 2026-11-01

### Added

- A "View lists" action on every friend opens the Friends' Wishlists tab
  showing only that friend's shared lists; accepting a friend request offers
  the same link.
- Search the lists shared with you by list or friend name.

### Improved

- Email invitations are checked before sending; invalid addresses are named
  and duplicates are ignored. Ctrl+Enter sends from the field.
- Friends are sorted by name with a count, and accepting, removing, or
  requesting friends updates the lists in place instead of flashing a spinner.
- Opening Friends' Wishlists from a link no longer flashes "Nothing shared
  with you yet" while lists load.

## [0.7.2] - 2026-10-31

### Improved

- Your gift exchange match stays on screen while the event page finishes
  loading, instead of flashing back to a spinner.
- The match shows how soon the exchange is ("today", "tomorrow", "in 12 days").
- My Reserved Items totals what you have reserved and, in a gift exchange,
  how much of the budget is left or exceeded, noting items without a price.
- Wishlist links in My Reserved Items open in the same tab, so Back returns to
  the event.
- With nothing reserved yet, My Reserved Items links straight to the event
  wishlists.

## [0.7.1] - 2026-10-30

### Fixed

- The event invitation page shows the host's name correctly instead of stray
  code, and its wording matches celebrations as well as gift exchanges.
- Creating an event with a blank name or an invalid budget now explains the
  problem next to the field instead of failing with a generic message.
- The create event page no longer shows a "Step 1 of 3" counter for a
  single form, and "Back to events" is a real link.
- Participants see whether their wishlist is already shared with an event, and
  celebration participants get the same prompt as gift exchange participants.
- Invitees whose invitation has no email on file get a link to their pending
  invitations instead of a dead end.

## [0.7.0] - 2026-10-29

### Added

- "Run it again" copies a past event (details, participants as new
  invitations, pairing rules) into a new event; copied gift exchanges avoid
  last time's pairings when possible.
- A private gift history on the Gift plan page and a gentle warning when you
  reserve something you already gave the same person.
- Wishlist owners can mark ideas as received after the occasion, with an
  optional thank-you to whoever reserved them.
- "Connect in person" on the Friends page: a short-lived code and QR code to
  become friends face to face.

### Fixed

- Drawing names and sending invitations no longer fail when SMTP is not
  configured.

## [0.6.0] - 2026-10-28

### Added

- A "Gift plan" page listing the gifts you reserved, grouped by recipient with
  totals, plus a per-gift "Mark as bought" toggle that stays private to you.
- A dashboard reminder for gifts still to buy.
- Optional birthdays (month and day only) shared with friends; upcoming
  friend birthdays appear on the dashboard within 30 days.
- Optional gift hints (sizes, favorites, things to avoid) shown on your
  wishlists to friends only, edited under Account > Gift profile.

## [0.5.0] - 2026-10-27

### Added

- Owners can select several ideas on a wishlist and organize them together
  from a new "Organize ideas" panel.
- Move ideas to another of your wishlists, or copy them (copies start fresh,
  without reservations or comments).
- Set priority, mark or clear most wanted, or remove many ideas at once, with a
  confirmation before removal. Up to 100 ideas can be organized at a time, and
  a moved idea's activity moves with it.

## [0.4.0] - 2026-10-19

### Added

- A dismissible get-started checklist on a new account's dashboard.
- "People you may know" suggestions on the Friends page, limited to people you
  already share an event or wishlist with.
- Organizers can reveal who drew whom once a gift exchange date has passed;
  members then see the names and the draw can no longer be reset.
- Owners are asked "Still want these?" about ideas unchanged for six months.

### Improved

- The gift button on grid cards opens reservation and comments inline instead
  of switching the page to list view.

## [0.3.2] - 2026-10-18

### Improved

- Shoppers see "Reserved by you" on the ideas they reserved, in both grid and
  list views, and list view now shows reservation status at all.
- A "Reserved by you" count and filter gather a shopper's own picks.
- Reserving or releasing an idea updates badges and counts immediately, and
  reservation panels no longer reload when unrelated page state changes.
- When someone else reserves an idea first, it updates to show it is taken.
- Gift buttons name their action, and reservation dates use the app's
  readable date format.

## [0.3.1] - 2026-10-16

### Improved

- Wishlist filtering now keeps the current result count and applied choices
  visible, so it is clear why fewer ideas are shown.
- Each search, priority, availability, comment, price, and budget choice can
  be removed directly without reopening the filter panel.
- Empty search results repeat the search phrase and provide a direct route
  back to every idea.
- Long product identifiers in filters and no-match guidance wrap on phones,
  keeping the recovery action visible without horizontal scrolling.
- Filter actions use clearer labels, so the local filter-panel reset and the
  full reset are easy to distinguish.
- Wishlist item actions wrap cleanly on phones, keeping gift coordination and
  owner controls reachable without horizontal overflow.

## [0.3.0] - 2026-10-15

### Added

- Wishlist owners can mark their most wanted ideas so they remain at the top
  of the order shared with shoppers.
- Owners can move ideas up or down in both grid and list views; those changes
  persist for everyone who can see the wishlist.
- The move controls work with a keyboard and clearly identify the item they
  affect.
- Wishlists now start in the owner's intentional order, while the existing
  priority, price, budget, name, and date sort choices remain available.
- Shoppers see the owner's ranked order and most-wanted marker but never
  receive owner-only ranking controls.

## [0.2.2] - 2026-10-14

### Improved

- People creating their first wishlist now see that action first on the
  dashboard and move directly into adding their first idea after creating it.
- New wishlists begin private, with clearer labels and explanations for
  wishlist names, collaboration, and sharing.
- The first-idea page confirms that the wishlist is ready and explains the
  quickest way to start filling it.

## [0.2.1] - 2026-10-12

### Fixed

- The dashboard no longer briefly returns to loading while interactive controls
  connect. Quick add, Needs attention, recently updated wishlists, and coming
  up events stay visible.

### Improved

- Browser verification now watches every dashboard section through hydration,
  protecting the complete dashboard from a post-render loading flash.

## [0.2.0] - 2026-10-11

### Added

- Gift-exchange shoppers can open their match's wishlist with the suggested
  budget already applied.
- A budget summary shows how many priced ideas fit, with a one-tap control to
  show only those ideas or return to the full list.
- Wishlists can sort ideas by budget fit, and each idea clearly says whether
  it is within budget, over budget, or missing a price.

### Fixed

- Malformed or out-of-range budget links safely show the regular wishlist
  instead of disrupting the shopping page.

## [0.1.40] - 2026-10-10

### Improved

- The large dashboard welcome now appears only until you have a wishlist or an event. New accounts that were invited to an event see that invitation first.
- Returning visitors get a compact dashboard header with one relevant next step: a pending invitation, a countdown to the next event within 30 days, a friend request, or an all-caught-up summary.
- Gift exchange countdowns say whether names are drawn and the budget, and never name your match.
- Dashboard labels use sentence case, and events dated today stay in Upcoming events for the whole day.

## [0.1.39] - 2026-10-10

### Added

- Paste a product link anywhere on a wishlist you can edit to start a new item with its details filled in.
- Quick add on the dashboard and a new Add to a wishlist page (`/add`) take a link, shared text, or an idea and let you choose the list.
- An Add to OpenWish bookmarklet sends the product page you're viewing, including its name, price, picture, and description, even from stores that block OpenWish.
- OpenWish can be installed as an app, and the installed app appears as a share target for product links on supported phones.

### Improved

- Product link import now reads compressed and large store pages, structured product data, and common store markup, so Amazon and many other stores import far more often.
- Shared text from shopping apps, short links, and tracking-heavy addresses are cleaned into a canonical product link, and the shared title is used when a store blocks lookups.
- Imports never replace details you already entered, show which store is being checked, and explain what was filled in.
- Successful lookups are cached briefly so repeat imports are instant, and product lookups use a burst-friendly per-user limit.

### Fixed

- Primary buttons keep the OpenWish purple when hovered, focused, or pressed instead of switching to the default blue.
- Shared text that puts the product name after the link now imports the right link and keeps the name.
- Amazon prices written in European format, such as 1.299,99, import at the right amount.
- A product link stays on the item when a lookup times out, is rate limited, or loses its connection.
- Product lookups retry a store's temporary server errors, not just 503 and 429 responses.
- The bookmarklet shortens long descriptions and titles so very detailed product pages still open OpenWish.
- A bare store address, such as `etsy.com/listing/...`, is no longer used as an item name.
- The Add item button is disabled while a product link is being imported.
- When a shopping app shares a product name with its link, that name is used instead of the app's title.
- Wishlist pages show add and edit controls only to people who can edit the list, including those with Edit or Admin sharing, so paste-anywhere works for them.
- A captured product image that can't load is left off the new item instead of being saved as a broken image.

## [0.1.38] - 2026-10-10

### Improved

- Enhanced entity model null-safety with required modifiers on non-nullable scalar properties (FriendRequest, Friend, Comment, CustomPairingRule, WishlistComment, ItemComment, ItemReaction, Notification, ItemReservation, WillPurchase, Wishlist, WishlistItem)
- Fixed Blazor form property initializer warnings by removing default assignments from SupplyParameterFromForm-decorated properties
- Improved EventService LINQ query type safety by explicitly marking navigation properties in ThenInclude chains
- Clarified entity relationships by consistently marking optional navigation properties as nullable while enforcing required scalar properties
- Reduced compiler warnings from 108 to 1 (unrelated Aspire configuration only)

## [0.1.37] - 2026-10-09

### Improved

- Enhanced null-safety in component rendering with improved defensive checks in WishlistItemModal
- Strengthened LINQ query type safety with explicit casting in SecretSantaSetup participant tracking
- Added null coalescing operators to event collection handling in GiftExchangeManager
- Improved EventInvitations lifecycle error handling with clear authentication failure messages
- Corrected entity model field nullability to properly align with database schema requirements

## [0.1.36] - 2026-10-08

### Improved

- Added comprehensive XML documentation to all core service interfaces (IWishlistService, IEventService, IFriendService, IActivityService) for better IDE IntelliSense and auto-generated documentation.
- Implemented consistent input validation with ArgumentNullException.ThrowIfNull() and ArgumentException.ThrowIfNullOrWhiteSpace() checks across 33 public methods in EventService, WishlistService, and FriendService.
- Enhanced accessibility of wishlist forms with aria-label attributes on icon-only buttons for improved screen reader support.
- Implemented aggressive per-user rate limiting (5 requests per minute per authenticated user) for product scraping endpoint to prevent abuse and protect server resources.

## [0.1.35] - 2026-10-06

### Improved

- Added comprehensive test coverage for notification service with 21 new tests covering creation, reading, marking as read, and deletion operations
- Added URL validation tests for product imports with 20 tests covering IPv4/IPv6 address safety checks and malformed URL rejection
- Added 4 new tests for wishlist item comment functionality with proper authorization verification
- Added 7 new tests for wishlist item reservation functionality including duplicate prevention and anonymous reservations
- Increased overall test coverage by 59% (from 208 to 285 tests)

## [0.1.34] - 2026-10-05

### Improved

- Failed invitation emails no longer create an apparently sent friend invitation.
- Failed invitation resends leave the original sent date intact so a retry remains clear.
- Bulk invitations surface delivery outages instead of reporting only a partial result.
- Accepted invitation friendships are saved before notifying the inviter, so a notification failure cannot leave a false acceptance alert.
- Inviting someone who has since registered clears their obsolete registration invitation, even if a friend request or friendship already exists.

## [0.1.33] - 2026-10-04

### Improved

- Single friend invitations accept addresses with surrounding spaces and use the trimmed address in the email and invite link.
- Completed friend invitations cannot be cancelled after they have been accepted or cancelled.
- Personal activity hides earlier history for removed wishlists while keeping the deletion record.
- Personal activity hides earlier history for removed gift ideas while keeping the removal record.
- Product links with malformed or unsafe image addresses still import available name, description, and price.

## [0.1.32] - 2026-10-03

### Improved

- Wishlist tabs now support arrow, Home, and End keys, keeping keyboard focus and the selected panel together without scrolling the page.

## [0.1.31] - 2026-10-03

### Improved

- Product link imports now read page metadata and image links reliably, fall back to product details when metadata is blank, and resolve relative images on redirected product pages.

## [0.1.30] - 2026-10-03

### Improved

- Wishlist activity no longer shows entries for removed gift ideas, even when viewing later pages of the feed.

## [0.1.29] - 2026-09-28

### Improved

- Inviting an existing friend by email now returns a clear conflict instead of a server error.
- Batch invitations skip duplicate email addresses regardless of casing and continue after invalid entries.
- A deleted notification cannot be deleted again or marked as read.
- Removed activity records no longer appear in your personal activity feed.
- Friends' activity no longer shows entries tied to removed wishlists or gift ideas.

## [0.1.28] - 2026-09-27

### Improved

- Friend requests to yourself now receive a clear conflict instead of creating a self-friendship.
- Requests to an unknown user now return not found without storing an invalid request.
- Email invitations recognize existing accounts regardless of address casing, sending a friend request instead of an unnecessary registration invitation.
- Repeat email invitations with different address casing reuse the pending invitation instead of creating duplicates.
- Accepting an invitation when the users are already friends now closes the pending invitation.

## [0.1.27] - 2026-09-26

### Improved

- Sending a friend request to someone you're already friends with, or who
  already has a pending request from you, now returns a clear conflict
  response instead of an unhandled server error.
- "Mark all as read" no longer shows a false error when there is nothing
  left to mark as read; it now quietly confirms everything is already read
  and keeps the notification list and unread badge in sync with that state.
- A genuine network failure while marking all notifications as read is now
  caught and reported instead of surfacing as an unhandled error.
- Wishlist item images without a name now get a descriptive fallback `alt`
  attribute so screen readers always announce something meaningful.
- After a draw, the gift match leads with your recipient's name, budget,
  exchange date, idea count, and a direct link to their wishlist.
- Wishlists put creating and adding ideas first, with clearer empty states,
  filter counts, readable priority and link labels, and a "Copy link" action.

## [0.1.26] - 2026-09-23

### Improved

- Release notes now offer a duplicate-safe retry that keeps the failure and
  retry progress visible until refreshed updates arrive.
- The theme control names the theme it will apply and updates that name when
  the current theme changes.
- Event creation now clearly supports both gift exchanges and celebrations.
- Standalone wishlist-item creation now provides page context, a return route,
  and a safe cancel action that cannot interrupt an in-progress save.
- Wishlist creation now uses the standard page header with concise sharing
  guidance and a consistent return route.

## [0.1.25] - 2026-09-22

### Improved

- Event loading failures are distinct from an empty event list and offer a
  direct retry.
- Event refresh failures keep previously loaded event cards available while
  explaining that the latest update could not be retrieved.
- Pending invitation loading failures remain visible instead of disappearing
  as though no invitations exist.
- Interrupted invitation acceptance safely reconciles on retry while keeping
  the invitation available until acceptance is confirmed.
- Interrupted invitation decline safely reconciles on retry while keeping the
  confirmation controls available until decline is confirmed.

## [0.1.24] - 2026-09-21

### Improved

- Friend requests now distinguish a loading failure from an empty inbox and
  provide a duplicate-safe retry.
- Comments stay unavailable when their current state cannot be loaded, avoiding
  a misleading empty thread and offering a duplicate-safe retry.
- Reservation controls stay hidden until reservation status is known, preventing
  shoppers from acting on stale availability or starting overlapping retries.
- Event wishlists distinguish initial and refresh failures from empty data while
  preserving previously loaded details.
- The mobile navigation toggle now reports whether its controlled menu is open
  or closed to assistive technology.

## [0.1.22] - 2026-09-20

### Improved

- Grid and list views now use the same accessible wishlist-item deletion
  confirmation.
- Delete controls prevent duplicate requests and clearly show when removal is
  in progress.
- Failed deletions stay in the dialog with safe retry guidance.
- Successful deletion updates the current view immediately without resetting
  search, filters, sorting, or layout.
- Repeated deletion requests safely reconcile a previously completed removal,
  while unexpected server responses are reported as failures.

## [0.1.23] - 2026-09-19

### Improved

- Gift Exchange is now the feature name for private name-draw events, making
  the workflow clearer for holidays, birthdays, teams, and family traditions.
- Secret Santa remains available as a familiar, optional style for any gift
  exchange; existing exchanges preserve that style after upgrading.
- Exchange setup adapts its event-name examples, date and budget guidance, and
  assignment language to the selected style.
- Organizers see clearer readiness labels and can make private assignments
  with an explicit confirmation that reflects their exchange style.

## [0.1.21] - 2026-09-19

### Improved

- Wishlist-item saves prevent duplicate requests and clearly show when an add
  or edit is in progress.
- Save failures stay in the item dialog with safe guidance, while stable
  request keys make repeated add attempts idempotent.
- Successful adds and edits update the visible wishlist immediately and
  announce the saved result without bypassing viewer privacy rules.
- Product-link imports validate web addresses and prevent overlapping paste or
  button requests.
- Product imports preserve the entered link and clearly distinguish imported
  details, a usable link without details, and a retryable failure.

## [0.1.20] - 2026-09-18

### Improved

- Wishlist overview now shows the number of lists, saved ideas, and shared
  lists at a glance before people start filtering.
- Wishlists shared by friends now have a clear purpose, route to friend
  management, and a guided empty state when nothing is available yet.
- Browser verification retries one incomplete route render before reporting a
  failure, preventing transient navigation timing from failing CI.

## [0.1.19] - 2026-09-18

### Improved

- Event details distinguish loading failures from loading progress and provide
  clear, duplicate-safe retry and exit actions.
- Event management distinguishes loading failures from loading progress without
  implying that settings were changed, and safely redirects non-organizers.
- Event edits prevent duplicate saves, announce completion, and keep actionable
  failures on the form.
- Participant removal requires confirmation, prevents duplicate requests, and
  safely reconciles interrupted results while keeping participant views in sync.
- Invitation declines require confirmation, explain the consequence, and never
  expose internal failure details.

## [0.1.18] - 2026-09-17

### Improved

- Sign-in explains when a session stays active, warns against using that option
  on shared devices, and groups account-recovery actions.
- Registration shows the complete password requirements before submission and
  provides a direct route back to sign-in.
- Password recovery explains its privacy-preserving result, uses email-friendly
  input, and provides a safe return to sign-in.
- Password reset shows the complete password requirements and names the action's
  outcome clearly.
- Confirmation-email recovery explains its privacy behavior, uses email-friendly
  input, and provides a safe return to sign-in.

## [0.1.17] - 2026-09-16

### Improved

- Two-factor settings show whether protection is on or off and prioritize the
  next useful action.
- Authenticator setup provides a truthful manual-key workflow and a
  mobile-friendly verification-code field.
- Recovery-code replacement explains that existing codes will stop working,
  keeps a safe exit visible, and presents new codes as an accessible list.
- Authenticator reset explains its immediate effect and keeps the current
  authenticator as the first action.
- Turning off 2FA explains the reduced protection, preserves a safe exit, and
  confirms the resulting account state.

## [0.1.16] - 2026-09-15

### Improved

- Account settings navigation stays labelled, reachable, and comfortably sized
  on smaller screens.
- Profile settings explain read-only and optional fields, support phone
  autofill, and name the save action clearly.
- Email settings show confirmation in text and explain when a changed address
  takes effect.
- Password settings connect the complete enforced length and character
  requirements to the new-password field.
- Personal-data actions state their outcomes, while account deletion offers a
  clear safe exit before the irreversible action.

## [0.1.15] - 2026-09-13

### Improved

- Wishlist cards provide explicit, named links for keyboard and screen-reader
  navigation.
- Wishlist settings expose loading progress and offer an actionable retry when
  loading fails.
- Friend-access failures remain distinct from a genuinely empty access list.
- Friend-access controls have clear names, visible labels, readable contrast,
  duplicate-change protection, announced outcomes, and comfortable touch
  targets.
- Event connections distinguish loading failures from having no available
  events and provide safe retry guidance.

## [0.1.14] - 2026-09-12

### Improved

- Event deletion failures are reconciled before retry, so interrupted responses
  cannot repeat a completed deletion.
- Pairing-rule loading failures are distinct from an empty rule list and
  provide a retry action.
- Pairing-rule changes are idempotent, reconcile interrupted responses, prevent
  duplicate requests, and announce success or actionable failure.
- Drawing names and resetting a gift exchange reconcile interrupted responses
  before allowing another action and show safe, actionable guidance.
- Invitation loading, friend selection, and invitation actions expose
  recoverable errors, progress, and completion.

## [0.1.13] - 2026-09-11

### Improved

- Personal wishlist failures now appear as actionable errors instead of an
  empty wishlist collection.
- Friends' wishlist failures are distinct from having no shared wishlists yet.
- Friend invitations prevent duplicate sends and communicate busy,
  authentication, success, and failure states.
- Friend loading and removal provide retryable errors, named actions, accurate
  sharing consequences, duplicate-action protection, and announced completion.
- The personalized dashboard communicates when its content is loading.

## [0.1.12] - 2026-09-10

### Improved

- The add-item action stays in the wishlist flow on phones, remains visibly
  labelled, and no longer covers nearby controls or content.
- Wishlist item edit, delete, filter, sort, and view actions provide
  comfortable mobile touch targets.
- Secret Santa setup actions use full-width mobile controls that are easier to
  reach without disturbing the step hierarchy.
- Comment deletion and reservation release confirmations provide comfortable
  mobile touch targets for both safe and destructive choices.

## [0.1.11] - 2026-09-09

### Improved

- Confirmation dialogs now contain keyboard focus, close with Escape, and
  return focus to the action that opened them.
- Wishlist visibility uses native, mutually exclusive choices with visible
  keyboard focus across supported browsers.
- Wishlist and item creation prevent duplicate submissions and keep actionable
  errors on the form instead of navigating away.
- Secret Santa assignment failures are distinct from an assignment that has
  not been drawn yet and include a retry action.

## [0.1.10] - 2026-09-08

### Improved

- Event cards now use an explicit, named link instead of pointer-only card
  navigation.
- Reserved-item refreshes announce progress and results, while errors, counts,
  and new-tab destinations provide clearer context.
- Friend-request actions name the person involved, prevent duplicate updates,
  and announce success or failure.
- Comment deletion now requires a focused confirmation, explains permanence,
  and communicates progress and completion.
- Reservation cancellation now requires a focused confirmation, explains when
  an item becomes available again, and communicates completion.

## [0.1.9] - 2026-09-07

### Improved

- Wishlist discovery filters as people type, provides a named clear action,
  and announces empty results.
- Friend invitations connect their email guidance, prevent empty submission,
  and announce validation and success feedback.
- The notification button communicates whether its keyboard-friendly modal
  panel is open, keeps background controls unavailable, and restores focus
  when the panel closes.
- Notification deletion names the selected notification, explains permanence,
  keeps keyboard focus contained, and starts on the safe action.
- Notification updates communicate busy, success, and failure states instead
  of silently ignoring unsuccessful actions.

## [0.1.8] - 2026-09-07

### Improved

- Wishlist item search is labelled and announces the number of matching ideas.
- Wishlist filters identify when they are open and which choices are active.
- Wishlist sorting identifies the current ordering choice.
- Grid and list controls identify the current wishlist view.
- Product URL import fields and the item dialog provide clearer labels,
  guidance, disabled states, predictable initial focus, and consistent actions.

## [0.1.7] - 2026-09-07

### Improved

- Event invitations, invitation decisions, event wishlists, and gift-exchange
  pairing rules now provide clearer keyboard and screen-reader context.

## [0.1.6] - 2026-09-07

### Improved

- Wishlist browsing, gift coordination, and event deletion confirmations now
  provide clearer controls and context for keyboard and screen-reader users.

## [0.1.5] - 2026-09-07

### Fixed

- Compiled OpenWish assemblies now report the same version as the published
  release metadata.

## [0.1.4] - 2026-09-07

### Fixed

- Google sign-in can now leave OpenWish without being blocked by the browser's
  form destination policy.

## [0.1.3] - 2026-09-07

### Fixed

- Google sign-in now reliably starts from the account login page.

## [0.1.2] - 2026-09-07

### Improved

- Loading updates now describe the content being retrieved for screen-reader
  users without announcing decorative button spinners.

## [0.1.1] - 2026-09-06

### Improved

- Wishlist product links now identify the item they open for screen-reader
  users and safely open in a new tab.

## [0.1.0] - 2026-09-05

### Added

- A public "What's new" page makes release highlights visible from the app.
- Reproducible browser verification now captures desktop and mobile evidence
  for the complete product experience across owner, guest, and friend roles.
- A screenshot walkthrough shows prospective users the dashboard, wishlists,
  events, gift exchange, friends, notifications, and mobile layout.
- An isolated agent-managed local environment can be promoted on port 9090
  without changing a developer's Aspire instance or data.

### Improved

- Secret Santa is now the default event path, with seasonal defaults, direct
  post-create setup, a five-step organizer checklist, bulk invitations,
  shareable invite links, one-tap wishlist attachment, and a simpler draw.
- Draw readiness now distinguishes accepted and pending participants, and only
  accepted participants can receive assignments.
- Secret Santa event cards and participant views now surface the next action,
  wishlist readiness, budget, and private shopping guidance on desktop and
  mobile.
- Self-hosted deployments now default to trusted proxy configuration, secure
  production cookies, browser security headers, login lockout, and abuse
  limits for invitation and product-scraping endpoints.
- Google sign-in now sends unconfirmed linked accounts back through email
  confirmation instead of repeatedly asking them to link the same account.
- Notification deletion now updates immediately and reports failures instead
  of closing without feedback.
- Creation forms now focus their first useful field, and wishlists use a
  compact, accessible icon picker instead of a full-width emoji input.
- Product metadata scraping validates every redirect and connection address,
  blocks private networks, and limits response size.
- Core page headings and actions use a shared layout for more consistent
  wishlist, event, and friend workflows.
- Dependency maintenance now covers NuGet, containers, dev containers, and
  GitHub Actions.
- Deterministic Development-only fixtures make collaboration, invitation,
  reservation, and authorization flows reproducible.

### Fixed

- Friend, notification, activity, event, and wishlist APIs now derive the
  acting user from the authenticated session and enforce ownership or
  membership before returning or changing data.
- Anonymous gift reservations no longer expose the reserver to other viewers,
  and wishlist owners receive no reservation details.
- Private wishlists cannot be attached to events or exposed through event
  membership.
- User-supplied links and email content are validated or encoded to prevent
  unsafe navigation and injected markup.
- Invitation registration now clearly shows that the invited email address is
  fixed and requires a new invitation to use another address.
- Wishlist mutations and collaboration actions now derive the acting user
  from the authenticated session instead of accepting a caller-supplied
  identity.
- Wishlist item updates now return the updated item consistently to both
  server-rendered and WebAssembly clients.
- Nullable timestamps can now be formatted safely, including in time zones
  whose UTC offset contains partial hours.
