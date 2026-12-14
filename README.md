# <img src="src/OpenWish.Web/wwwroot/images/openwish-color.svg" alt="OpenWish logo" height="42" style="vertical-align: middle;"> OpenWish

**Thoughtful gift giving, without duplicate purchases or spoiled surprises.**

OpenWish is a self-hosted home for the wishlists, private gift coordination,
and name draws that make a small group's celebrations feel easy. Keep the
planning with the people you trust—not a marketplace, ad network, or public
profile.

[See the features](#what-makes-openwish-different) ·
[Take the tour](#a-tour-of-one-gift-season) ·
[Run it yourself](#installation) ·
[See how it is built](.docs/DEVELOPING.md)

<img src=".docs/images/walkthrough/readme-home.png" alt="Alex's OpenWish dashboard with a countdown to the Holiday Gift Exchange, a friend request waiting, quick add, upcoming birthdays, and recently updated wishlists" width="900">

## What makes OpenWish different

**Surprises stay surprises**

- OpenWish hides reservations and purchases from signed-in list owners.
  Shoppers can reserve anonymously, hiding their name from other shoppers.
  Item comments are visible to everyone who can see the item.
- Choose **Public by link** to share a wishlist with people who do not have
  an account. The link opens without shopping status. Shoppers can choose
  to reveal it, and owners can let guests reserve gifts and mark them as
  bought. Guests can manage their reservations from the same browser.
- A private gift history gently warns you before you give someone the same
  gift twice.
- Viewer-specific privacy protects private lists, sharing choices, and
  name-draw assignments. Connected apps never see reservations, purchases, or
  comments.

**Gift exchanges that run themselves**

- Create an event for a holiday, birthday, or team tradition, with a date,
  budget, and an organizer checklist that always shows the next step.
- Invite friends, whole circles, or any email address. Invitees can join with
  an account or as a guest with no account at all.
- Draw names privately with optional pairing rules, such as keeping partners
  from drawing each other. Each person unwraps only their own match.
- After the occasion, reveal who drew whom to the group, then "Run it again"
  next year without repeating last year's pairings when possible.
- Add events to your calendar and get branded invitation, draw, and reminder
  emails when SMTP is configured.

**Wishlists that are faster than a notes app**

- Paste a product link from almost any store: OpenWish fills in the name,
  price, image, and store. Add ideas from your phone's share sheet when
  installed, from a bookmarklet, or by typing a quick note.
- Rank ideas, mark what is most wanted, set priorities, and organize many
  ideas at once: move, copy, archive, or mark them received.
- Share a list privately, with every friend, with chosen friends or circles,
  or with an event. Collaborative lists let others add ideas too.
- Gift hints share sizes, favorites, and things to avoid. Shoppers can filter
  a list by their exchange budget.
- Copy a list as text, print it, or download it as CSV. Export and import
  every list you own as JSON.

**Shopping that stays organized**

- "My gift plan" gathers everything you reserved by person and occasion, with
  budgets, over-budget flags, bought and wrapped progress, and a copyable
  shopping list.
- The dashboard surfaces what needs you now: invitations, friend requests,
  gifts still to buy, names to draw, and upcoming birthdays, which you can
  download to your calendar.

**Friends, not followers**

- Connect by request, email invitation, or in person with a short-lived code
  and QR code. Suggestions come only from people you already share with.
- Group friends into circles, like Family or Book club, to share lists or
  invite people to events in one step.
- In-app notifications let you mark each one read only when you are done.

**Connected apps and AI assistants**

- Let apps you trust add, update, and remove ideas on only the lists you
  choose, labeled with where each idea came from.
- Operators can turn on an MCP server so people can ask an AI assistant such
  as Claude, ChatGPT, or Copilot to save gift ideas. See
  [connected apps](.docs/INTEGRATIONS.md).

**Yours to run**

- Install it as an app on phones and computers, with an offline page, light
  and dark themes, and a layout checked at phone, tablet, and desktop widths.
- Self-host the published Docker image with your own PostgreSQL database.
  Sign in with a password, optional Google sign-in, and two-factor
  authentication.
- An operator console shows the version, database and email health, and
  every account. Administrators choose open, invite-only, or closed
  registration and can send a test email. The first account administers a
  new server; see [the operator console](.docs/SELF_HOSTING_GUIDE.md#operator-console).
- "What's new" in the app explains each release in plain language.

## A tour of one gift season

These screenshots follow a fictional group planning a holiday exchange: Alex
organizes, Jordan and Taylor shop, and a guest joins without an account. They
use synthetic data generated by the committed browser journey—never real user
information.

### Start with an idea, not a spreadsheet

Save useful details as soon as you have them: a product link, a price, where
to buy it, and how much it matters. Search, filters, and ranking keep a
growing list useful when the moment to shop arrives.

<img src=".docs/images/walkthrough/readme-wishlist.png" alt="Alex's Family Gift Ideas wishlist connected to the Holiday Gift Exchange, with list actions, search, filters, and ideas ranked by priority" width="900">

Gift hints tell shoppers what fits and what to avoid, right above the ideas.

<img src=".docs/images/walkthrough/wishlist-gift-hints.png" alt="Jordan's Favorites wishlist showing gift hints for sizes, favorites, and things to avoid above a board game idea" width="900">

### Turn a group plan into a private exchange

The organizer checklist shows what is done and what comes next: invite the
group, collect wishlists, check readiness, and make assignments.

<img src=".docs/images/walkthrough/readme-exchange.png" alt="Gift exchange setup for the Neighborhood Gift Exchange, with a five-step organizer checklist highlighting Invite your group as the next step" width="900">

Guests can join from an invitation link without creating an account. Their
email stays private, and they only ever see their own match.

<img src=".docs/images/walkthrough/guest-invitation-desktop.png" alt="A guest invitation to the Cabin gifts exchange, with the exchange date, suggested budget, a name field, and Accept invitation and Decline buttons" width="900">

Once names are drawn, each participant sees who they are shopping for, the
suggested budget, and a shortcut to ideas within it.

<img src=".docs/images/walkthrough/event-details-dark.png" alt="Holiday Gift Exchange in the dark theme, showing Alex's private match, the suggested budget, a Shop within budget button, and a note that matches stay private" width="900">

### Shop together without giving the game away

Reserve an idea, optionally anonymously, and ask other shoppers a question.
The list owner never sees reservations, and OpenWish warns you if you have
already given something similar.

<img src=".docs/images/walkthrough/duplicate-gift-warning.png" alt="A shopper's gift options for a Cast-Iron Skillet, with a warning about a similar past gift, a Reserve anonymously option, and a comment box" width="900">

Your gift plan keeps every reserved gift in one private place, grouped by
person with budgets and progress.

<img src=".docs/images/walkthrough/gift-plan.png" alt="My gift plan showing gifts reserved, still to buy, and estimated total, with an over-budget warning and Mark as bought, Store, and Release actions" width="900">

### Share with the right people

Circles group friends so you can share a list or invite people to an event in
one step.

<img src=".docs/images/walkthrough/friend-circles.png" alt="The Friends page Circles section with a Book club circle containing JordanDemo and a control to add another friend" width="900">

### Bring ideas from your other apps

Connect an AI assistant or a trusted app, choose which lists it may use, and
disconnect it whenever you like.

<img src=".docs/images/walkthrough/integrations-mcp.png" alt="Integrations page opening on its MCP section, with the server address to copy into an AI assistant and a Connected apps section beside it" width="900">

### Built for the phone in a store aisle

The same lists, matches, and quick capture work on a phone, in light or dark.
OpenWish follows your device theme by default; pick Light, Dark, or System
from the account menu.

<table>
  <tr>
    <td><img src=".docs/images/walkthrough/wishlist-mobile.png" alt="Family Gift Ideas on a phone with Add item, list actions, search, and the first ranked idea" width="260"></td>
    <td><img src=".docs/images/walkthrough/match-unopened-mobile-dark.png" alt="A gift exchange match on a phone in the dark theme, waiting to be unwrapped with an Open my gift button" width="260"></td>
    <td><img src=".docs/images/walkthrough/quick-add-mobile.png" alt="Add to a wishlist on a phone, with a field for a link or idea and tips for adding ideas from a phone or computer" width="260"></td>
  </tr>
</table>

<img src=".docs/images/walkthrough/theme-choice-dark.png" alt="The Friends page in the dark theme with the account menu open, showing Account settings, the language picker, and Light, Dark, and System theme buttons with Dark selected" width="900">

## Built with dependable, portable tools

OpenWish is an ASP.NET Core [.NET 11](https://dot.net/) application with Blazor
server rendering and interactive server components, PostgreSQL via Entity Framework
Core, and published Docker images. It is designed to be understandable to the
person who runs it as well as useful to the people who use it.

Docker images are [published on GitHub](https://github.com/mitch-b/OpenWish/pkgs/container/openwish-web).

## Developing

[![Open in GitHub Codespaces](https://github.com/codespaces/badge.svg)](https://codespaces.new/mitch-b/OpenWish)

See the [development guide](.docs/DEVELOPING.md) for local setup, automated
browser verification, and the isolated agent-managed environment. Read
[`PRODUCT_DIRECTION.md`](PRODUCT_DIRECTION.md) for the principles used to
evaluate contributions.

## Installation

### Docker Compose

Since OpenWish depends on an external datasource (PostgreSQL), if you don't already have a PostgreSQL instance to use, you can run an instance alongside the OpenWish application using Docker Compose:

```yaml
services:
  sql:
    image: postgres:18
    container_name: openwish-postgres
    environment:
      POSTGRES_USER: "openwish"
      POSTGRES_PASSWORD: "YourStrong!Passw0rd"
      POSTGRES_DB: "OpenWish"
    volumes:
      - openwish-data:/var/lib/postgresql
    ports:
      - 5432:5432

  web:
    image: ghcr.io/mitch-b/openwish-web:latest
    container_name: openwish-web
    environment:
      - TZ=America/Chicago
      - ConnectionStrings__OpenWish=Server=sql;Port=5432;Database=OpenWish;User Id=openwish;Password=YourStrong!Passw0rd;
      - OpenWishSettings__OwnDatabaseUpgrades=true
      - OpenWishSettings__DataProtectionKeysPath=/key-ring
    volumes:
      - openwish-keys:/key-ring
    ports:
      - 5001:8080
    depends_on:
      - sql

volumes:
  openwish-data:
  openwish-keys:
```

Keep the private `openwish-keys` volume across deployments so sign-ins and
account links survive container replacement. See the [key storage guide](.docs/SELF_HOSTING_GUIDE.md#sign-in-and-key-storage).

The first account registered on a new server becomes its administrator. When
upgrading an existing server, add
`- OpenWishSettings__Administrators__0=you@example.com` (a confirmed account
email) to open **Administration**. See
[who is an administrator](.docs/SELF_HOSTING_GUIDE.md#who-is-an-administrator).

See [package versions](https://github.com/mitch-b/OpenWish/pkgs/container/openwish-web/versions) for published tags. Use `{year}{month}` tags (for example, `202601`) to manage upgrades.

## License

This project is licensed under the Apache License 2.0 - see the [LICENSE](LICENSE) file for details.
