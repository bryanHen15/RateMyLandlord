# Building Rater

A .NET MAUI app where renters rate landlords and buildings, backed by live NYC public housing records and New Jersey building facts so a building is useful to look up even before anyone has reviewed it.

## Features

- **Search & browse** properties, sorted by rating, review count or address. Cards show a live warning for open HPD violations.
- **Property pages**: tenant rating breakdown (maintenance, communication, habitability, lease fairness), reviews, and an **NYC public records** card:
  - a "Problems on record" list first, so the serious items aren't buried
  - open HPD violations by class (A non-hazardous, B hazardous, C immediately hazardous), and open city orders
  - 311 housing complaints from the last 12 months
  - latest open violations and the HPD-registered company or managing agent (private people's names are never shown)
  - **court, safety and pest records**: HPD vacate orders, Buildings Department summonses not marked resolved, marshal evictions (3 years), open housing court cases, tenant harassment findings, bedbugs from each building's latest annual filing, and rat inspections
  - **"Before you sign"**: official tenant information with links, for New York City and New Jersey
  - "whole lot" vs "just this building" for tax lots with several buildings
- **New Jersey addresses**: statewide address matching, with property type, year built and number of homes where the state has them. Typing a street without a town offers matching NJ addresses. The state removes owner names from this data, so the renter enters the landlord when writing a review. Violations aren't shown; each building links to the state's housing inspection search.
- **Landlord pages**: combined tenant ratings across a company's properties plus its NYC portfolio from HPD registrations (buildings, open violations, portfolio health, borough filter).
- **Reviews**: star ratings, current/former tenant, "would you rent here again?", quick tags ("Pests", "Deposit returned"…), pros and cons. Property pages show the "would rent again" share and the most-mentioned tags. Reviews can be edited or deleted.
- **Review rules** are accepted before the first post. Email addresses, phone numbers, links, apartment numbers and threats are refused, by the app and again by the server.
- **Report**, **dispute** (with one appeal) and company replies when shared reviews are on; **block** a reviewer's review either way. One review per person per building.
- **Publishing delay**: with shared reviews on, others see a new review after 2 to 48 hours.
- **Delete my data** (About tab) removes the person's reviews and anonymous account.
- **Saved** tab: tap "♡ Save" on any building to keep a shortlist while apartment hunting; recently viewed buildings appear there and as "Jump back in" chips on the Search tab.
- **About** tab: appearance (light by default, dark, or match system), how scores work, data sources, review rules and privacy.
- **Look**: clean light design with a blue accent (#2563EB): soft tinted page headers with dark text, white cards, and a slate (not black) dark mode. The window has its own title bar so it matches the app's theme on Windows and Mac.
- **Accessibility**: colors meet WCAG AA contrast in both themes (status text ≥ 4.5:1, white on score badges ≥ 4.8:1, unfilled stars ≥ 3:1); page and section titles are real headings; badges, star rows, stat tiles and cards have spoken descriptions; the star rating is made of buttons (Tab + Enter/Space); on Windows, cards and links are keyboard focusable with a visible focus ring, and text fields get an indigo outline when focused.
- **Share** a building's snapshot (rating plus public records) to a group chat or email from the property page.
- **Scores**: a building or company gets a score only once it has 3 reviews.
- **Verified tenant badge (prototype, hidden)**: the document upload step is turned off until documents can actually be checked. The code stays; debug builds have demo Approve/Reject buttons.

## Data sources

All free, no API keys:

| Source | Used for |
|---|---|
| [NYC GeoSearch](https://geosearch.planninglabs.nyc/) | address → BBL (tax lot) / BIN (building) |
| NYC Open Data `wvxf-dwi5` | HPD housing maintenance violations |
| NYC Open Data `erm2-nwe9` | 311 service requests (HPD agency) |
| NYC Open Data `tesw-yqqr`, `feu5-w2e2` | HPD building registrations and contacts |
| NYC Open Data `6z8x-wfk4` | Marshal evictions |
| NYC Open Data `59kj-x8nc` | HPD housing litigations (incl. harassment findings) |
| NYC Open Data `wz6d-d3jb` | Bedbug annual filings |
| NYC Open Data `tb8q-a3ar` | HPD vacate orders |
| NYC Open Data `p937-wjvj` | Health Department rat inspections |
| NYC Open Data `6bgk-3dad` | Department of Buildings summonses (counts only; respondents' names aren't fetched) |
| [NJ_Geocode](https://www.nj.gov/njgin/edata/geocoding) | New Jersey address → location, tax block and lot |
| [NJ Parcels + MOD-IV](https://nj.gov/njgin/edata/parcels/) | New Jersey property type, year built, homes (no owner names) |

Reviews are saved on the device (`landlords.json` in the app data folder). With **shared reviews** switched on (below), they also sync through Supabase so every user sees everyone's reviews.

## Shared reviews (Supabase)

Off by default: with no settings the app keeps reviews on the device only. To switch it on:

1. Create a free project at [supabase.com](https://supabase.com).
2. In the SQL editor, run [`supabase/schema.sql`](supabase/schema.sql). It creates the tables, the one-review-per-building rule, moderation and the access rules.
3. Authentication → Providers → turn on **Anonymous sign-ins**.
4. Copy the project URL and the **anon public** key into `RateMyLandlord.Maui/CloudConfig.cs`. Never put the `service_role` key in the app.

Each install signs in anonymously, so people can edit and delete only their own reviews, and report or dispute other people's. To moderate in the app, open About, tap **Copy my anonymous ID** and add it in the SQL editor with `insert into moderators values ('<id>');`. A **Moderation** button appears. That ID lives only on that device, so before launch moderators should get their own sign-in with a second factor. The same actions work in the SQL editor (every one is logged with your reason):

```sql
select * from moderation_queue();                          -- reports, disputes and appeals
select moderate_review('<review id>', 'hide', 'why');      -- or restore, verify, reject
select decide_dispute(<number>, true, 'why');              -- true removes the review
select post_reply('<review id>', 'their words', 'how you checked who sent it');
insert into blocked_terms values ('<word to refuse>');
```

### Backups

The free Supabase plan keeps none. `supabase/backup/backup.sh` saves every row to a private file on your computer and
`supabase/backup/restore.sh` puts it into an empty project; each explains how at the top. A restore has been practised
between local databases (`supabase/tests/backup_restore.sh`), not yet on a real Supabase project.

## Project layout

```
RateMyLandlord.Maui/
  MainPage.*              Search / browse
  PropertyDetailPage.*    Building page (reviews + public records)
  LandlordPage.*          Landlord / management company page
  AddReviewPage.*         Review form + add property
  PropertyStore.cs        Local storage, models, weighted scoring
  PublicRecords.cs        NYC geocoding, violations, 311, registration
  NjPublicRecords.cs      New Jersey geocoding and parcel facts
  PublicRecordLookup.cs   Sends an address to NYC or New Jersey records
  LandlordRecords.cs      HPD portfolio lookup for a landlord
  Verification.cs         Verified-tenant prototype
  ShareText.cs            Text for the share sheet
  CloudConfig.cs, CloudSync.cs   Shared reviews via Supabase (off until configured)
  ReviewRules.cs          Rules text and the check on what people type
  AboutPage.cs            About tab
  ModerationPage.cs       Reports, disputes and appeals, for people in the moderators table
supabase/schema.sql       Database tables and security rules for shared reviews
docs/                     Privacy policy, community guidelines and web pages (drafts, not published)
  RatingUi.cs, PropertyCards.cs   Shared UI pieces (badges, bars, star control, cards)
  Resources/Styles/       Colors.xaml + Styles.xaml (indigo theme, light & dark)
RateMyLandlord.Tests/     xUnit tests for scoring, record parsing and sharing (no MAUI workload needed)
.github/workflows/        Runs the tests on every push
```

## Tests

```bash
dotnet test RateMyLandlord.Tests
```

The test project compiles the app's non-UI files directly, so it runs on Windows, Mac or Linux with only the .NET 10 SDK.

Two more checks need Postgres (and Docker for the second). GitHub Actions runs all of them on every push.

```bash
supabase/tests/run.sh   # who can read and change what in the database
supabase/tests/backup_restore.sh  # backup and restore drill (not run by Actions)
supabase/e2e/run.sh     # the app's sync code against a real server, with only the sign-in faked
```

## Running it

### Windows (Visual Studio)

Open `RateMyLandlord.Maui.slnx` (repo root), pick **Windows Machine**, and run. Or from a terminal:

```powershell
dotnet build RateMyLandlord.Maui -f net10.0-windows10.0.19041.0
```

### Mac

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download).
2. Install the MAUI workload:
   ```bash
   sudo dotnet workload install maui
   ```
3. Install **Xcode** from the App Store, open it once to accept the license, then:
   ```bash
   xcode-select --install
   ```
4. Clone and run as a Mac app (Mac Catalyst):
   ```bash
   git clone https://github.com/bryanHen15/RateMyLandlord.git
   cd RateMyLandlord
   dotnet build -t:Run -f net10.0-maccatalyst RateMyLandlord.Maui/RateMyLandlord.Maui.csproj
   ```
5. For an editor, use **VS Code** with the *.NET MAUI* extension (it includes C# Dev Kit), or **JetBrains Rider**. Visual Studio for Mac has been retired.

The iOS simulator works the same way with `-f net10.0-ios`. Android needs the Android SDK and an emulator.

> So far the app has only been built and tested on **Windows**. Expect some layout tuning on Mac and phones (e.g. the four-across stat tiles).
> The Mac app starts with an empty local review list, because reviews live on each device until there's a backend.

## Roadmap

- Test and adapt the layouts for Mac, iPhone and Android
- Upload verification documents to private storage for moderator review
- Move NYC lookups server-side with caching and an Open Data app token
- More NYC data: rent stabilization, DOB complaints
- Before store release: fill in the contact line in the privacy policy and host it, store screenshots and listing text, check the app name isn't taken
