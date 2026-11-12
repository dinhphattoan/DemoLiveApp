# Frontend

The browser application lives in `web/` and uses React, TypeScript, Vite,
React Router and MUI.

## Local development

From the repository root:

```powershell
npm --prefix web install
npm --prefix web run dev
```

By default, Vite proxies `/api` to `http://localhost:5080`; run the API at that
address. For a separately hosted API, set `VITE_API_BASE_URL` to its origin
(without an `/api` suffix) before starting Vite. Cross-origin deployments must
also configure the API's exact allowed origin, credentialed CORS, cookie
SameSite/Secure settings and HTTPS as described in `backend.md`.

The typed fetch client in `src/api/client.ts` sends cookies, disables caching
for API responses, obtains a fresh antiforgery request token for each unsafe
request and attaches `X-CSRF-TOKEN`. Tokens stay in memory and are never saved
to browser storage. API ProblemDetails are raised as `ApiError`, including
status, code, field errors, clash conflicts and deadline dates.

The application theme and global styles are in `src/theme` and `src/styles.css`.
`npm run build` performs strict TypeScript checking followed by the Vite
production build; `npm run lint` and `npm run test -- --run` run lint and
one-shot Vitest checks.

## Routes and access

- `/login` and `/register` are anonymous-only; sign-in, registration and
  sign-out refresh the identity-bound antiforgery token.
- `/roster`, `/history`, `/profile` and `/roster/bookings/:bookingId` require
  authentication. Deep links are returned to after sign-in.
- `/roster/new` and `/balance` are Community-only.
- `/admin/finance`, `/admin/rules` and `/admin/accounts` are Admin-only.
- `/` redirects to `/roster`; unknown paths show a not-found page.

The app shell exposes Roster, History, Balance, Profile and the Admin menu as
appropriate for the signed-in role. Its single Create Booking action is at the
top-left and only appears for Community accounts. `/auth/me` restores the
session; only a 401 is treated as signed out, while API failures remain visible
and retryable.

The roster stores repeated `branch`, `library` and `genre` IDs plus `ref`,
`from` and `to` in the URL. It translates those filters to the backend's
repeated `branchIds`, `libraryIds` and `genreIds` query keys. Branch selections
narrow library options; OR-within/AND-between matching remains authoritative
on the server. The visible inclusive date window defaults to seven days and
cannot exceed 31 days. Library sections load 30 books at a time; each
See more action requests only that section's next page. Refresh and stale
request cancellation use the live roster API.

Click a book row or title to open its monthly calendar. Each date contains
keyboard-accessible booking spans; selecting a date lists all its bookings in
start/end-time order in the right-hand agenda. Selecting a span opens the existing
booking details. Month navigation and Today load the full month for that book,
independently of the list's date/reference filters. The library's time zone is
displayed and its local date defines Today. Calendar book, library and selected
date are stored in the URL and retained when opening/closing booking details.
Changing list filters, including reference search, returns to the matching book
list rather than leaving the search confined to an open book calendar.
Book rows show at most six booking chips; `+N more` opens the calendar on the
first hidden booking's date. Calendar cells show at most three spans; their
`+N more` action selects the date and reveals all bookings in the uncapped agenda.
Rows, chips, dates and spans have hover and keyboard-focus cues. The calendar's
left-side back button and branch → library → book breadcrumb provide navigation
back to the list. When a library belongs to multiple branches, the breadcrumb
shows the selected owning branches, or all owning branches if none were selected.

The Community-only `/roster/new` route overlays the roster with a responsive
right-side create panel. Single-book selection and multi-book candidates use
the catalog API; multi-select supports branch/library/genre filters, 30-book
pages and an unbounded “Select all N matching” action that loads every selected
book page. Schedules support one date or daily, weekly and monthly recurrence.
Client validation uses the owner library's `nowLocal`; `/bookings/preview`
provides current prices, rule version, date counts and deadlines. Saving first
checks current active rules for advisory clashes, then relies on the server's
atomic create contract as the definitive check. Every successful create
returns one shared server reference for all books in that save, with separate
booking IDs for individual detail/edit/cancel operations. Reference search finds
all matching books (using See more for additional pages). Lock/deadlock retries are explicit and terms
changes require reviewing and accepting the refreshed preview again.

Booking details open as a roster overlay and use `GET /bookings/{id}`. The
roster is a persistent parent route: opening, switching or closing details
changes only the child panel, without remounting or reloading the roster or
calendar. Their selected date, entries and scroll position stay in place.
The owner's library time zone is shown for occurrence deadlines. Community owners
can edit time or recurrence, cancel one upcoming date, or cancel the whole
booking; admins and non-owners are read-only. Edit and cancellation requests use
the synchronous booking mutation endpoints and refresh the returned detail.
The panel preserves the source reference, warns before charged dates split into
fixed bookings, and links between source and split references. Late cancellation
warnings use the server-provided deadline; return is automatic and has no UI
action.

The profile page loads `/profile`, branches and genres together. It edits only
name, date of birth, bio, preferred branch and favorite genres; email, age and
account timestamps remain read-only. Saves use credentialed `PUT /profile` and
surface the API's field-level validation.

History reads the authenticated owner's paged `/bookings/mine` results. The
Active, Cancelled, Returned and All filters live in the `status` query parameter;
pages load 30 booking rules at a time. Completed is not a booking status. Each
row shows the original recurrence, library time zone, status and split-from
reference, and opens its whole-rule detail panel.

The Community-only balance page uses the owner-scoped `/balance` snapshot,
`/balance/charges` and `/balance/refunds` paged lists, and the per-occurrence
refund detail endpoint. Refund lists support the server's status and order
filters; charge/refund pages load in bounded batches. Charges link to the
current split booking when applicable. The interface is read-only: there is no
top-up or manual ledger action.

Admin-only finance uses `/admin/finance` and its paged transaction endpoint;
totals are charges minus completed refunds, while initial grants remain visible
only in transaction history. The Rules & books page reads `/admin/rules` and
creates new immutable rule versions with `PUT`, then pages catalog books and
saves hourly price edits with `PUT /admin/books/{id}`. Existing booking terms
and prices are snapshots and are not rewritten. Accounts are searched and
paged from `/admin/accounts`; confirmed role changes use the exclusive
Community/Admin role endpoint, and the server protects the last administrator
and revokes the target's active sessions.
