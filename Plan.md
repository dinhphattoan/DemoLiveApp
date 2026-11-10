Please share 2 things in this box:
1) a link to a real app you built — something we can click through ourselves (not a video, a screenshot, or a Figma mockup). Choose the app you put the most thought into — the one where you made the key decisions yourself, not your employer or customers. It can be work-related, as long as the decisions were yours.2) a short writeup (within 1,000 characters), explain: what the app does, why you built it, the story behind the app, how it helps you or anyone else, and which decisions were yours to make and tradeoffs. Writeup could be in a Google Docs, Notion, HTML else where and shared as link here.If the answer to this question does not include a link to a real app and a short writeup, your application will be auto rejected.   Updated todo list
# Library Booking System
## Project Overview
Build a reservation system for distinct available books across libraries and branches. Registered community users—including individual readers, schools, other libraries, and book-scanning vendors—use the same booking flow. A book row is one separately available book, not a shared title and not a copy-inventory record.
The system supports a booking roster, booking management, user profiles, searches, a demo-credit ledger, cancellation and refund rules, and a return-status check so the next reserver can see whether the book is confirmed back. It does not take real payments or lend money.
## Technology Stack
- **Frontend:** React, TypeScript, TSX, Vite, and a client-side router- **Backend:** ASP.NET Core Web API, MVC, and a generic repository pattern- **Authentication:** ASP.NET Core Identity with account registration, login, and logout- **Database:** PostgreSQL  - Support composite keys and JSONB columns where appropriate.  - Store instants as `timestamptz`. PostgreSQL normalizes these to UTC. The booking owner's IANA time zone is a separate value and is the only zone that gives a booking its wall-clock time and calendar dates.- **Cross-origin requests:** Configure CORS to allow the frontend to call the API.
## Data Model
### Book
- Title- Remark- Summary- Author, optionally linked to a user profile- Version- Genre tags- Created date- Modified date- Library- Hourly booking price, in demo USD. An admin edit applies only to bookings created after the edit.
### Genre Tag
- Name- Major/category- Enum value- Color integer, mapped to a color dictionary in the frontend
### User Profile
Extend the ASP.NET Core Identity user with:
- Name- Age- Date of birth- Bio- Favorite genres (many-to-many)- Branch- Created date- Updated date
### Branch
- Name- Facilities, stored as JSONB in PostgreSQL- Created date- Modified date- Libraries
A branch can be associated with multiple libraries, and a library can be associated with multiple branches. Represent this relationship with a many-to-many join table.
### Library
- Name- Created date- Modified date- Branches- Books- Booking-owner time zone, an IANA zone id such as `Asia/Ho_Chi_Minh`. Every user books in this zone. It is not the viewer's zone.
A library can be associated with multiple branches and contains books available for booking.
### Booking
One saved booking is one row. A recurrence is one rule on that row, not one row per date.
- Book id. This is the clash identity. A book row belongs to one library, so two book rows never clash, including when they share a title in different libraries.- Library id, plus library name stored as a snapshot for display. The name is not used in the clash check.- Booking-owner time zone, snapshotted from the library. Later library zone changes do not rewrite this booking.- Appointment start and end, as times of day in that zone. The appointment must stay inside one calendar day in that zone: start is before end. Overnight appointments are not supported. Persisted instants are UTC.- Schedule type: `SingleDate` or `Recurrence`- Period start and period end, as inclusive calendar dates in the booking-owner zone. A single-date booking sets both to the selected date.- Recurrence rule, when the schedule type is `Recurrence`: interval (`Daily`, `Weekly`, or `Monthly`), every N (integer, at least 1), selected weekdays for weekly, and day of month for monthly- Removed dates, a JSONB array of booking-owner calendar dates (`YYYY-MM-DD`). Empty on a new single-date booking. A removed date is free for another reservation.- Occurrence outcomes, a JSONB array keyed by those same calendar dates. This is where a recurrence stores what happened on each target date. Editing the rule does not delete past outcomes and does not keep a copy of the replaced rule.- Price and policy snapshot: hourly price, currency (`USD` demo), cancellation deadline, and refund rule copied at save. Admin changes do not alter this snapshot.- Status: `Active`, `Cancelled`, `Completed`, or `Returned`. Only `Active` bookings occupy dates. Return and charge state for one date live in that date's outcome, not in a second booking row.- Remark- Booking created at, stored in UTC- Booking reference number (maximum 20 characters). One number per row, not per date.- Created-by user profile
### Identity History
Use the default ASP.NET Core Identity tables and include user login and history data as required.
## Booking Reference Number
Generate a unique reference number for each booking in this format:
```textBKYYYYMMDDxxxxx```
- `YYYYMMDD` is the booking owner's calendar date when the booking is saved, not the viewer's local date.- `xxxxx` is a daily incremental number beginning at `00001`.- The sequence starts over each day.- Store booking timestamps in UTC.- Generate the reference number when the booking is successfully saved.
## Frontend Routes and Search
Use client-side routing so pages can be opened and navigated to by URL.
Place a tab bar with roster filters at the top of the page:
- **Branch:** Selecting branches makes their associated libraries available for selection.- **Library:** Allow multiple selections.- **Genre:** Allow multiple selections.- **Booking reference number:** Search by reference number.
A button Refresh to fetch the latesrt information result query from booking
Combine selected branches, libraries, and genres using OR logic within each filter group. Combine the booking reference number with the other filters using AND logic.
- Display small, color-coded labels for `BookedByMe` and `BookedByOther` below the filter tab bar.- Below the tab bar, display the matching books in library sections. Show a separate booking roster for each selected library.
### Booking Roster
Provide an API-backed roster that can be refreshed and filtered. Display bookings in sections grouped by library.
Each roster entry should show:
- Book title- Whether the booking belongs to the current user or another user- The other user's name, when applicable- Appointment start and end times- Booking reference number
Display up to 30 books by default in each relevant result set, with a **See more** action to load the next 30. Show an empty state for libraries with no matching books.
### User Profile Page
Display user profile information in a two-column table:
- First column: Field name- Second column: Field value
Provide an **Edit** action that turns editable values into inputs, and a **Save** action to persist changes.
### My Bookings History Page
Show the user's booking history in a list or card layout. Indicate whether each booking is currently active or has been completed or returned, and allow filtering by status.
### Creating Bookings button (Top left of the page)
Place a booking action at the bottom center of each section. Selecting it opens a booking request panel that slides in from the right. On desktop, the panel should be approximately 30% of the viewport width; use responsive sizing on smaller screens.
#### Select Booking Scope
Allow users to choose between:
- **Single book:** Select one book to book.- **Multiple books:** Select multiple branches and libraries; use the matching books as booking candidates.
#### Set Appointment Time
Allow users to enter the appointment start and end times.
#### Choose Booking Schedule
Allow users to choose between:
- **Single date (ad-hoc):** Select one date. This is stored as a one-date rule: period start and period end are that date, and expansion yields only that date.- **Recurrence:** Select a recurrence interval and an inclusive date range.
Recurrence intervals, shown as radio buttons:
- Day: every N days, N at least 1- Week: one or more Monday-to-Sunday checkboxes, every N weeks, N at least 1. The week is Monday through Sunday.- Month: day D of every M months, D from 1 to 31, M at least 1
Save either choice as one booking row. Do not insert a row for each date. Creating a booking uses the reject-on-clash policy in [Clash check](#clash-check). Editing uses the action rules in [Editing Bookings](#editing-bookings). Both call the same detection steps.
### Clash check (On both ad-hoc booking and editing action)
This is the only clash algorithm. Create and edit must not invent a second comparison.
A clash is allowed to be decided only after both rules have been turned into actual dates. Appointment-time overlap and period overlap only throw away pairs that cannot clash. They must never be returned as a clash by themselves.
#### What can clash
- Compare only `Active` bookings for the same book id.- Ignore `Cancelled`, `Completed`, and `Returned` bookings. They occupy no dates.- A booking never clashes with itself. Create has no self id. Edit passes the id being changed and the checker drops that row before comparison.- Two different book rows never clash, even when the titles match or the appointment times match. That is why the same title can be booked in two libraries at once.- The roster and the checker use the same expansion. A removed date is not shown and is not occupied.
#### Input the checker rejects before any clash decision
Reject the request with a validation error, and save nothing, when any of these is true:
- Appointment start is missing, appointment end is missing, or start is not before end.- The appointment crosses midnight. Start and end are times of day on the same calendar date.- Period start is after period end.- Schedule type is `Recurrence` and N or M is less than 1.- Weekly recurrence has no weekday selected.- Monthly day is outside 1 to 31.- The rule expands to no dates at all, before clash removal. Example: a weekly Tuesday rule whose period is only Wednesday 18 November 2026.
#### Appointment-time filter
Appointment times are half-open: `[start, end)`.
Two appointments overlap only when `requestStart < existingEnd` and `existingStart < requestEnd`.
- 14:00–15:00 and 15:00–16:00 do not overlap. The second starts exactly when the first ends.- 14:00–15:00 and 14:30–15:30 overlap.- If this test fails, stop for that existing booking. It is not a clash. Do not expand dates.
#### Period filter
Periods are inclusive calendar dates: `[periodStart, periodEnd]`. A single-date booking uses the selected date for both ends.
Two periods overlap only when `requestStart <= existingEnd` and `existingStart <= requestEnd`.
- November and December do not overlap.- A single date of 17 November overlaps a period of 1 November–30 November.- If this test fails, stop for that existing booking. It is not a clash. Do not expand dates.
Tuesday 14:00–15:00 in November–December and Thursday 14:00–15:00 in November–December pass both filters. They are not a clash yet. The date step must still run and will find no shared date, so the booking is allowed.
#### Expand a rule to actual dates (Conversion when checking clashing)
Expand only inside the intersection of the two periods. A date outside that intersection cannot be shared.
Drop a date when it is in that rule's removed-dates list. Ignore a removed date the rule would not have generated. Duplicate removed dates count once.
Store and compare dates as calendar dates in the booking owner's time zone, not as weekday names, day-of-month numbers, or the viewer's local dates. A monthly "17th" and a weekly "Tuesday" cannot be compared as settings. 17 November 2026 is a Tuesday. 17 December 2026 is a Thursday. Only the first can clash with a Tuesday rule.
Expansion rules:
- **Single date:** the period date, unless it is removed.- **Daily, every N days:** a date inside the period whose day count from period start is divisible by N. 1 November with N = 2 yields 1, 3, 5 November, and so on, through period end.- **Weekly, every N weeks:** week 0 is the Monday–Sunday week that contains period start. A date is included when it is inside the period, its weekday is selected, and the number of weeks from week 0 to that date's week is divisible by N. A Tuesday that falls before period start is excluded by the period, not by the weekday.- **Monthly, day D of every M months:** month 0 is the month of period start. Visit month 0, M, 2M, and so on. If that month does not contain day D, skip the month. Do not move 31 January to 28 February or to 1 March. Include the date only when it is inside the period.
#### Confirm the clash
After both filters pass, expand the request and the existing booking. A shared date is a clash with that existing booking. Record the date and the existing booking's reference number.
No shared date means no clash, even though the appointment times and periods overlapped.
Return at the first shared date only for that existing booking; still check the other existing bookings. The caller needs every conflicting date, not only the first one.
Worked checks:
- Weekly Tuesday 14:00–15:00 against weekly Thursday 14:00–15:00, both November–December: filters pass, no shared date, allowed.- Weekly Tuesday 14:00–15:00 against monthly day 17 at 14:00–15:00: clash on 17 November 2026 only. 17 December is a Thursday, so it is not a clash.- Weekly Tuesday with 17 November already in removed dates against a single-date booking on 17 November: no clash. The removed date is free.- 14:00–15:00 against 15:00–16:00 on the same date: stopped by the appointment filter, allowed.
#### Candidates loaded for one book
Inside the book lock described below, load `Active` bookings for that book id except the booking being edited. Then apply the appointment filter, the period filter, and the date comparison. Do not load or compare bookings for any other book.
#### Concurrency
Expanded dates are not rows, so a PostgreSQL exclusion constraint on time ranges cannot see them and must not be the final guard.
For one request:
1. Open one database transaction.2. Lock each candidate book row with `SELECT ... FOR UPDATE`, in ascending book id order. Edit locks the one book on the booking being changed.3. Run the clash check again under that lock. The frontend check is not trusted.4. Insert or update only the bookings this plan says to save.5. Commit.6. If the lock cannot be acquired, or the transaction deadlocks, roll back, save nothing, and return HTTP 409. The client may retry.
Two users can both pass an in-memory check before either commits. The book-row lock makes the second user wait and then see the first user's saved rule.
#### Result the API returns
If any requested date clashes, save nothing for the entire request and return the conflicts. The UI shows an OK modal listing each conflicting date; acknowledging it closes the modal. Do not partially save conflict-free dates or books.
`skippedDates` is not a database field or part of this policy's response. Persisted `removedDates` are only for dates explicitly canceled from an existing recurrence. Detected clashes are returned as conflict details and are never saved as removed dates.
Each conflicting date includes:
- Calendar date- Appointment start and end- The other booking's reference number- The other user's display name when the current user is allowed to see it
On success, return the saved booking or bookings and their reference numbers.
### Create policy
Use this policy for a new single-date booking and a new recurrence. Do not use it for an edit of an existing appointment time or recurrence setting.
After all affected book rows are locked:
1. Expand the requested rule. The new row starts with an empty removed-dates list.2. Run the clash check against other `Active` bookings for every requested book.3. If any requested date clashes, do not insert any rows or generate reference numbers. Return the conflicts for the OK modal.4. If no dates clash, insert all requested `Active` rows and generate reference numbers only after the inserts succeed.
The frontend may run the same expansion against the latest roster and show known clashes in the OK modal before submitting. That result is advisory. The server repeats the check under the lock; if a new clash appeared, it returns the conflicts and saves nothing.
### Editing Bookings
When a user selects a booking label in the roster, show that booking's rule in a panel that slides in from the right. Do not show a separate record for each date. Provide **Cancel** and **Edit**.
Every edit loads the current row, checks that the current user owns it, and builds a proposed rule. The clash check compares the proposed rule with other `Active` bookings and excludes this booking id. If the check or the save fails, the stored row stays unchanged.
#### Cancel one date
No clash check. The date is being freed, not reserved. Apply the cancellation and charge rules in [Cancellation, charge, and refund](#cancellation-charge-and-refund).
- The date must be one the current rule generates and must not already be removed. Otherwise reject the action as invalid.- Append that booking-owner calendar date to removed dates and record the outcome on that date.- Leave the rule and the reference number in place. Later roster queries and clash checks skip that date.- Do not delete the row. If every generated date is now removed, the row stays `Active` and simply expands to no roster entries.
#### Cancel the whole booking
No clash check. Apply the same per-occurrence cancellation rule to every date the rule still generates. Do not rewrite outcomes for occurrences that have already started.
- Set status to `Cancelled` when no current or future date remains reserved.- Keep the row, the reference number, and past outcomes for history.- Every date this action releases becomes free immediately, including dates that were not already in the removed-dates list.
#### Edit the appointment time
Reject policy. Do not skip dates on this action. The new time applies only to occurrences that have not started. Past outcomes stay on the row.
- Proposed rule: same future dates, same removed dates, new appointment start and end.- Run the clash check for those future dates only.- If any of those dates clashes, save nothing and return those conflicts. Do not add them to removed dates.- If none clash, update the appointment times used by the current and future dates.
A Tuesday rule moved from 14:00–15:00 to 15:00–16:00 is allowed against an existing 14:00–15:00 booking, because the appointment filter finds no overlap. The same move is rejected when another active booking already has that Tuesday at 15:00–16:00.
#### Edit the recurrence settings
Reject policy. This covers interval, N or M, selected weekdays, monthly day, and period start or end.
The edit form loads the current appointment time and recurrence period. Compare each generated occurrence with the current instant in the booking-owner zone. An occurrence whose appointment start is already past is not part of the proposed rule. Keep its outcome. Do not save the replaced rule settings; this feature does not use them.
- Build the proposed rule from the new settings, limited to occurrences that have not started.- Keep a future removed date only when the new rule would still generate it. Keep past outcomes even when the new rule would not generate those dates.- Run the clash check only on the future dates the new rule would still reserve.- If any of those dates clashes, save nothing and return the conflicts. Do not silently add the conflicting dates to removed dates. The user asked to keep the new rule, not to have future dates removed from it.- If none clash, replace the current recurrence fields. Past outcomes remain.
#### Switch a recurrence to a single date
Reject policy for the one chosen date.
- Proposed rule: `SingleDate`, period start and period end equal the chosen date, removed dates empty.- The chosen date does not have to be one of the old recurrence dates.- Run the clash check for that one date, excluding this booking.- If it clashes, save nothing. The old recurrence stays reserved.- If it does not clash, replace the recurrence with the single-date rule and clear removed dates. The other dates from the old rule become free because the saved rule no longer generates them. Keep the same booking id and reference number.
#### Switch a single date to a recurrence
- Proposed rule: the new recurrence, starting from an empty removed-dates list.- Run the clash check, excluding this booking. The old single date is not an opposing booking.- If any expanded date clashes, save nothing. The original single-date booking stays as it was.- If no date clashes, replace the row with the recurrence rule. Keep the same booking id and reference number.
#### Edit result
Use the same modal as create. Say whether the row changed. On a rejected edit, say that nothing was saved and list each conflicting date with the other reference number.
## Logic Problem and Solution
### Multiple bookings for the same book at the same time
Detection is always the clash check above. Any clash blocks the entire save request.
- **Create, including single-date and recurrence:** save all requested bookings only when none of their expanded dates clash. Otherwise save nothing and return the conflicts for the OK modal.- **Edit appointment time, edit recurrence settings, or switch a recurrence to a single date:** save the change only when no remaining date clashes. Otherwise leave the stored booking unchanged and return the conflicts.- **Switch a single date to a recurrence:** save the change only when no expanded date clashes. Otherwise leave the original single-date booking unchanged.- **Cancel one date or cancel the whole booking:** no clash check. Those actions only free dates. Charge and refund follow [Cancellation, charge, and refund](#cancellation-charge-and-refund). A late cancellation still releases the date.
Enforce it in three layers:
1. **Frontend pre-check:** Run the same expansion against the latest roster before submit. Show known clashes immediately. This can be wrong by the time the request reaches the server, so it never authorizes the save.2. **Backend check inside a transaction:** Validate the request, lock the book rows in book-id order, and run the clash check again. Apply the create or edit policy only after that locked check. Do not check and then insert in separate transactions.3. **Book-row lock, not an exclusion constraint:** Hold `SELECT ... FOR UPDATE` on each affected book until commit. Return HTTP 409 when the lock cannot be acquired. Do not add a PostgreSQL exclusion constraint on appointment ranges. The occupied dates are calculated from the rule and the removed-dates list, so the constraint would not see the dates that actually clash. This wait-and-409 behavior is acceptable for the current demand.
## Time zone
The booking owner is the librarian side of the library, not each customer. All customers use that library's time zone when they read or enter an appointment, a recurrence weekday, or a calendar date. A user in another region does not change the booking's meaning.
PostgreSQL stores the resulting instants in UTC. The zone id is stored beside them. Display converts UTC back into the snapshotted booking-owner zone.
## Cancellation, charge, and refund
This is a demo-credit flow. It is not a payment provider, a top-up flow, or lending.
A new account starts with a demo balance of 1000 USD. The user cannot add funds, withdraw, or otherwise operate the balance. Booking charges and completed refunds are the only balance changes. If the balance is too low when a charge is due, the balance may become negative and the booking still proceeds. Adding funds and lending are out of scope.
### What is charged
Price is per hour per book, prorated by the booked minutes. One occurrence costs `hourly price × appointment minutes / 60`, rounded half up to USD cents. A recurrence is not charged in advance. Each occurrence is charged only when its own cancellation deadline is reached.
The booking panel shows the one-occurrence price, the cancellation deadline, and the refund rule before the user confirms. Confirming records agreement and snapshots those values from the admin rules and the book price. The snapshot is what that booking uses, including for later occurrences of the same recurrence.
### Deadline
The admin rule page sets how long before an occurrence starts the customer may cancel without a charge. The deadline is calculated from that occurrence's start in the booking-owner zone.
- Before the deadline, the customer may cancel that occurrence. Nothing has been charged, so there is no refund to process. The date is released.- At the deadline, charge that occurrence and record it on the outcome. Do not wait until the appointment starts, and do not block the charge because the balance is negative.- After the deadline, the customer may still cancel. That is a late cancellation. Release the date, keep the customer accountable for the charged amount, and apply the snapshotted refund rule. Do not add another penalty.
Canceling one date and canceling the rest of a series use this same per-occurrence rule. Occurrences that have already started keep their recorded outcomes.
### Refund rule
The admin chooses one rule:
- **No refund:** a late cancellation keeps the full charge.- **Refund on cancellation:** refund the configured percent of that occurrence's charge. The percent is 0 through 100. The other part of the charge stays with the service.
The rule also sets the hours required to complete a refund. A refund stays in progress for that many hours, then the refund amount is added to the user's demo balance. The booking date is already free while the refund is in progress. Cancelling before the charge exists does not create a refund.
### Return status
The clash check reserves the appointment. It does not prove that the book was handed back. Any community user who owns the booking can mark an occurrence returned. Until then, after the appointment, that occurrence stays accountable as not returned.
This status does not create a second clash rule and does not cancel the next reservation. The roster shows it so the next reserver can see that the book is not confirmed back. That is the handoff friction this flow is meant to make visible.
## Account pages
Community is the only booking role. Admin is a separate assignment for the pages below. A simple assignment page can mark a login as community or admin. It is not a full permission or venue-management product.
After login, a community user has a balance page with three sections. Each section shows a short layout and a **See more** action that opens a modal list.
- Current demo balance.- Booking charges already taken, separate from the balance summary.- Refunds in progress, with an order filter. Opening one refund shows its amount, when it completes, and the canceled booking it came from.
An admin has three pages:
- **Finance:** the total of booking charges minus completed refunds, plus the transaction history.- **Rules and books:** the cancellation deadline and the refund rule. Below that, the books available in the library. Editing a book's hourly price or other booking information affects only bookings created after the save.- **Account assignment:** assign a login to community or admin.
## Known limitations
- No add-funds, withdrawal, external payment, or lending flow. A negative demo balance is allowed, and the booking still happens.- One community booking role. Admin exists only for the finance, rule, book-price, and assignment pages.- Superseded recurrence settings are not kept. Past occurrence outcomes are kept.- The book-row lock and HTTP 409 response are enough for the current demand.
