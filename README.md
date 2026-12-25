# SupportFlow

SupportFlow is a local help desk API for internal IT teams. Requesters track tickets by reference number, confirm a resolution, or reopen a ticket. Technicians manage the queue and record each resolution attempt. Administrators manage accounts and categories and assign or transfer work.

The API exposes 35 operations through Swagger. It uses C# on .NET 10, EF Core, SQL Server 2022, and JWT bearer authentication. API error messages are in Portuguese.

On December 17, 2026, a temporary deployment on Azure Container Apps preserved a ticket, its eight history events and an attached PNG across a replica restart. The environment was removed after the test. See the [Azure test results and activity log](docs/azure-demo.md#live-rehearsal) or [reproduce the demo](docs/azure-demo.md#local-checks-with-no-azure-account). CI builds and tests the code without deploying it.

## Run locally on Windows

Install PowerShell, the .NET 10 SDK, and Docker Desktop with Linux containers enabled. Keep local ports 14339 and 7243 available. Docker Compose starts SQL Server 2022 Developer Edition with `ACCEPT_EULA=Y` for local development.

To run the API directly on Windows, open PowerShell in the repository root and run

```powershell
dotnet restore
dotnet build
.\Start-Local.ps1
```

Open [Swagger UI](https://localhost:7243/swagger/index.html). If the browser warns about the HTTPS certificate, check its trust status with `dotnet dev-certs https --check --trust`. To trust the local development certificate, run `dotnet dev-certs https --trust` and confirm the Windows prompt.

The script creates `.env` on first use. It contains the JWT signing key, the database password, and the shared demo password. Git ignores this file. Keep it private and retain it for as long as you use the database volume. Editing the file after initialization does not change passwords already stored in SQL Server.

The API runs in `Development`. SQL Server listens on `127.0.0.1:14339` and stores data in a persistent volume. When the database is ready, the API applies migrations and loads the demo data. This setup uses a SQL Server administrator account and shared demo credentials. Use it only for local development.

Press Ctrl+C in the API terminal to stop the server. Run `docker compose stop sql` to stop the database. To resume with the same data, run `.\Start-Local.ps1` again. Use `-DatabaseOnly` to start just the database or `-NoBuild` to reuse an existing native build.

### Run the API in a Linux container

This option requires PowerShell 7.2 or later, Git, Docker Desktop in Linux container mode, and the project's restored packages. It also works when Windows blocks locally built project DLLs.

```powershell
dotnet restore
.\Start-Local.ps1 -Docker
```

The container builds the API from source in Release mode and serves [Swagger UI](https://localhost:7243/swagger/index.html) on the same port, bound to `127.0.0.1`. Run only one API instance at a time. Both modes use the same demo database and default attachment directory.

The container generates its own development HTTPS certificate, which may trigger a browser trust warning. The `-NoBuild` option applies only to the native build. Press Ctrl+C to stop the API container. Run `docker compose stop sql` if you also want to stop the database.

## Walk through the API in Swagger

All paths below use the `/api/v1` prefix. The five demo accounts share the `Seed__Password` value from the local `.env` file. Copy everything after the first equals sign, including any trailing equals sign.

| Account | Role | What to try |
| --- | --- | --- |
| ana@example.com | Requester | Open, view, cancel, and reopen her tickets or confirm a resolution |
| bruno@example.com | Requester | Verify that another requester cannot access Ana's tickets |
| carlos@example.com | Technician | Claim, classify, return, and resolve assigned tickets |
| lia@example.com | Technician | Receive transfers and perform the same actions as Carlos |
| marina@example.com | Admin | Manage users and categories, assign or transfer tickets, and close resolved tickets for inactive requesters |

### Open and inspect a ticket

1. Use Ana's email and the local demo password in `POST /auth/login`. In **Authorize**, paste the `accessToken` value without the `Bearer` prefix. The JWT expires after 15 minutes.
2. Check the current identity with `GET /auth/me`. Pick an active category ID from `GET /categories`.
3. Send the example below to `POST /tickets` with your chosen category ID. Expect 201, a `Location` header, a unique `protocol`, status `Open`, priority `Normal`, and a null assignee.
4. Pass the exact `protocol` value to `GET /tickets/{protocol}`. Check `GET /tickets/{protocol}/history` for a `Created` event with sequence number 1. Pages start at `page=1` and default to `pageSize=20`, with a maximum of 100 items.
5. Replace Ana's token with Bruno's. Both requests for Ana's ticket should return 404. Carlos and Marina can read the ticket, but attempts to open a ticket with either account return 403.
6. Restart the API without removing the database volume. Sign in as Ana and retrieve the same ticket.

```json
{
  "title": "Network unavailable",
  "description": "The reception computer has lost its connection.",
  "categoryId": 3
}
```

The title and description limits are 150 and 4,000 characters respectively. Invalid fields return 400. An unknown or inactive category returns 422. The server identifies the requester, assigns the ticket number, and saves the opening event in one transaction. Errors use the Problem Details format.

### Browse the queue

Use `GET /tickets`. Requesters see only their own tickets. Technicians and administrators see `Open` and `InProgress` tickets by default. The queue lists `High` priority before `Normal`, then sorts each group by oldest ticket first, using the ticket number to break ties.

Combine `status`, `priority`, `categoryId`, `assigneeId`, `requesterId`, and `search`. Search accepts part of a title or a complete ticket number. Pagination defaults to `page=1` and `pageSize=20`, up to 100 items. The total counts only matching tickets visible to the current user.

### Assign and transfer a ticket

Sign in separately as Carlos and Lia and record each account's `id` from `GET /auth/me`. Switch accounts by replacing the token in **Authorize**. Choose one of Ana's open tickets and copy the Base64 `rowVersion` from the queue or ticket details. Include it in each JSON request below. After every 200 response, use the returned version for the next action.

Prefix each path in the table with `/tickets/{protocol}` and replace `{protocol}` with the selected ticket number.

| Account | Operation | Fields in addition to `rowVersion` | Expected result |
| --- | --- | --- | --- |
| Carlos | `POST /claim` | None | `InProgress` with Carlos |
| Carlos | `PATCH /category` | `categoryId` of a different active category | Updated category |
| Carlos | `PATCH /priority` | `priority` set to `High` and a `reason` | High priority |
| Marina | `POST /transfer` | Lia's `assigneeId` and a `reason` | `InProgress` with Lia |
| Carlos | `POST /return-to-queue` | `reason` | 403, unchanged version |
| Lia | `POST /return-to-queue` | `reason` | `Open` with no assignee |
| Marina | `POST /assign` | Carlos's `assigneeId` | `InProgress` with Carlos |

Check `GET /tickets/{protocol}/history` for seven events, including the opening. Carlos's rejected attempt creates no event. A stale version returns 409. Retrieve the latest ticket and review the change before retrying. Repeating the current category or priority also returns 409. A blank required reason or a reason longer than 1,000 characters returns 400. An invalid assignee or category returns 422.

### Resolve, reopen, and confirm a ticket

Continue with the ticket assigned to Carlos. Use the same `/tickets/{protocol}` prefix and include the latest `rowVersion` in each POST. Retrieve the current version with `GET /tickets/{protocol}`. Swagger uses the most recently authorized account.

| Account | Operation | Fields in addition to `rowVersion` | Expected result |
| --- | --- | --- | --- |
| Carlos | `POST /resolve` | `resolution` set to “Replaced the cable” | `Resolved` with no assignee |
| Ana | `POST /reopen` | `reason` set to “The connection dropped again” | `InProgress` with Carlos |
| Carlos | `POST /resolve` | `resolution` set to “Replaced the switch port” | `Resolved` |
| Ana | `GET /solutions?page=1&pageSize=20` | No body | Both resolution attempts in chronological order |
| Ana | `POST /confirm` | None | `Closed` with `closedAt` populated in the ticket details |

Replace the sample version below with the value returned by the server.

```json
{
  "resolution": "Replaced the cable",
  "rowVersion": "AAAAAAAAB9E="
}
```

A resolution requires nonblank text up to 4,000 characters. Each attempt includes its event sequence number, author, and timestamp. The list accepts 1 to 100 items per page. Other requesters receive 404. Reopening returns the ticket to the technician who recorded the latest resolution. If that technician is inactive, the ticket returns to `Open` with no assignee.

### Cancel a ticket or close it as an administrator

- As Ana, open another ticket and send `POST /tickets/{protocol}/cancel` with `rowVersion` and `reason` before anyone claims it. Expect `Cancelled` and a null `closedAt`. If Carlos tries to claim it using the latest version, he receives 409.
- As Marina, use `POST /tickets/{protocol}/administrative-close` with `rowVersion` and `reason`. The ticket must be `Resolved` and its requester must be inactive. If Ana is still active, the response is 409. The integration suite uses a disposable SQL Server database to verify deactivation and the recorded author and reason for closure.

Reasons must contain nonblank text up to 1,000 characters. Tickets never close automatically. You can still read `Closed` and `Cancelled` tickets. Use the `status` filter to find them in the team queue.

### Add comments and attachments

For `POST /tickets` and `POST /tickets/{protocol}/comments`, choose the request body format under **Try it out**. Use `application/json` for text alone. To attach files, use `multipart/form-data` and repeat the `files` field for each file.

1. As Ana, open a ticket with `title`, `description`, `categoryId`, and a PDF. Check the ticket number, version, and the `Created` and `AttachmentsAdded` events.
2. As Carlos, claim the ticket and save the returned version. Submit a comment with text in `content` and attach a PNG. Expect 201. Comments leave `rowVersion` unchanged and require no version in the request. Each comment records `Commented` and, if it includes files, one `AttachmentsAdded` event for the batch.
3. As Ana, call `GET /tickets/{protocol}/comments` and `GET /tickets/{protocol}/attachments`. Use `page` and `pageSize` to navigate the results. The initial PDF has a null `commentId`. The PNG references Carlos's comment.
4. Download a file with `GET /tickets/{protocol}/attachments/{id}` using the ticket number and attachment ID. The same request as Bruno returns 404. Using that attachment ID with a different ticket number also returns 404.
5. Restart the API with the same SQL volume and private attachment directory. Download both files again as Ana and verify their contents.

To post a comment without files, send a JSON body such as

```json
{ "content": "The network is back up on the second floor." }
```

Comments require text up to 4,000 characters. Requesters can comment on their own `Open` or `InProgress` tickets. Only the assigned technician can reply, and only while the ticket is `InProgress`. Administrators can read the conversation. In `Resolved`, `Closed`, or `Cancelled`, the conversation is read-only for the requester and the support team.

| Condition | Result |
| --- | --- |
| Up to three PNG, JPEG, or PDF files, each at most 5,000,000 bytes | Accepted if all files pass validation |
| Invalid text, a multipart form without files, or more than three files | 400 |
| File exceeds the size limit | 413 |
| Unsupported request format | 415 |
| Empty file or mismatch between the extension, media type, and file structure | 422 |

The server checks file signatures and structural elements. These checks do not scan files for malware. If any file fails validation, the API rejects the entire submission.

### Repeat a request without opening another ticket

A client that loses the answer to `POST /tickets` cannot tell whether the ticket exists. To repeat the request safely, send a new UUID in the optional `Idempotency-Key` header and use the same value in every attempt.

| Request | Result |
| --- | --- |
| Without the header | Opens a ticket, as always |
| New key | Opens a ticket and returns 201 |
| Known key with the same text, category, and files | Returns the original ticket with 200, in its current status |
| Known key with any difference | 409 with `IDEMPOTENCY_KEY_REUSED` and the `protocol` of the original ticket |
| Value that is not a UUID | 400 |

Each requester has their own keys. The key is saved in the same transaction as the ticket, so a refused request does not spend it, and simultaneous attempts open a single ticket.

### Store attachments locally

The private directory `src/SupportFlow.Api/.supportflow-files/` sits outside the web root and Git ignores it. To choose a different directory, set `Attachments__Directory` to an absolute path dedicated to the local database. Back up the files and database together. SQL Server stores metadata, including the internal storage key and SHA-256 hash.

Only committed attachments are available for download. Each upload creates a `.pending` marker per file. On startup, the API checks for interrupted uploads, keeps files referenced by the database, removes unreferenced remnants, and skips active uploads.

### Manage users and categories

Sign in as Marina. Use `GET /admin/users` and `GET /admin/categories` to list active and inactive records. Pages start at 1, default to 20 items, and allow up to 100. All 11 administrative operations require the `Admin` role.

1. Send `{"name":"Printers","description":"Local printing"}` to `POST /admin/categories`. Save the ID from the 201 response.
2. In `POST /admin/users`, provide `fullName`, `email`, `password`, and `role`. Use a new test email, a unique password, and the `Technician` role. Verify the active account with `GET /admin/users/{id}`. A duplicate email or category name returns 409.
3. Sign in as the new technician and save the token. As Ana, open a ticket in the new category. As Marina, call `POST /tickets/{protocol}/assign` with the technician's `assigneeId` and the ticket's `rowVersion`.
4. Try `POST /admin/users/{id}/deactivate` for the technician. Expect 409 with `TECHNICIAN_BUSY`. Transfer the ticket to Lia with a reason and the current version. Deactivation should now return 204. The old token receives 401 from `GET /auth/me` even after `POST /admin/users/{id}/activate`. Attempting to deactivate the last active administrator returns 409 with `LAST_ACTIVE_ADMIN`.
5. Rename the category with `PATCH /admin/categories/{id}`. Omitting the description preserves it. Sending `{"description":null}` clears it. Call `POST /admin/categories/{id}/deactivate`. The category disappears from `GET /categories`, selecting it returns 422, and earlier events retain the original name. Restore it with `POST /admin/categories/{id}/activate`.
6. Repeat an activation or deactivation. The API returns 204 again and leaves data and sessions unchanged.

`PATCH /admin/users/{id}` accepts only `fullName` and `email`. Changing the email ends all sessions for that account. Changing only the name keeps sessions active. The available roles at creation are `Requester`, `Technician`, and `Admin`. The API seeds demo accounts only when the users table is empty. If you change a demo email, use the new address for future logins, including after an API restart.

### Sign out of all sessions

Sign in twice with the same account and save both tokens. Send `POST /auth/logout` with one token and no request body. Expect 204. Both tokens should now receive 401 from `GET /auth/me`. Other accounts remain signed in. The Swagger UI logout button only clears the browser's token.

## Reproduce the local MVP acceptance check

Use a fresh local setup with its own SQL volume and attachment directory. The automated test below runs against disposable data if you already have a demo environment you want to keep.

1. Sign in as Ana. Open a ticket with a small PNG using `multipart/form-data`. Send the file as `image/png` in the `files` field. Save the ticket number and attachment ID. As Bruno, verify that both the ticket and the download return 404.
2. As Carlos, claim the ticket, post a comment, and record a resolution. As Ana, reopen the ticket with a reason. Have Carlos record a second resolution and Ana confirm it. Copy the latest `rowVersion` for each state change.
3. Record the history and stop the API. Start it again using the same command and storage. Sign in again. Check that the ticket is `Closed` and its history still contains the eight events in order. Verify both resolutions and compare the downloaded PNG with the original using `Get-FileHash`.
4. As Bruno, verify that the ticket, history, solutions, comments, attachment list, and download still return 404.

The integration test also checks a priority change and a handoff through the queue. To run just that test with Docker Desktop running, use

```powershell
dotnet test tests/SupportFlow.IntegrationTests --filter FullyQualifiedName~Closed_ticket_preserves_two_resolutions
```

For the full suite in Linux containers, run `.\Test-Docker.ps1` after `dotnet restore`.

## Run tests and maintain the project

```powershell
dotnet build
dotnet test --no-build
```

The integration suite uses Testcontainers to start disposable SQL Server instances with separate test data. The demo volume stays intact. Docker downloads any missing images on first use. To work with EF Core migrations, restore the local tool with `dotnet tool restore`.

### Run tests in Linux containers

To test from source without loading project DLLs on Windows, use PowerShell 7.2 or later and Docker Desktop in Linux container mode. From the repository root, run

```powershell
dotnet restore
.\Test-Docker.ps1
```

The script copies source files and restored packages into a temporary directory. The .NET 10 SDK builds in Release mode on Linux and runs the same suite against a disposable SQL Server 2022 instance on an internal network with no published ports. The demo API can stay offline. Private attachments, `.env`, Windows binaries, and the Docker socket stay outside the containers. The script removes the test environment when it finishes.

Run `dotnet restore` again after changing dependencies. Docker may need to download images on first use. These results apply to Linux. Running the suite in containers leaves Windows DLL execution policies unchanged.

## Project structure

| Project | Responsibility |
| --- | --- |
| SupportFlow.Api | Controllers, JWT authentication, errors, Swagger, and local startup |
| SupportFlow.Core | Accounts, categories, ticket numbers, queue, assignment, classification, ticket lifecycle, and persistence contracts |
| SupportFlow.Infrastructure | EF Core, migrations, transactional writes, and access-controlled queries |
| SupportFlow.UnitTests | Domain rules and ticket number formatting |
| SupportFlow.IntegrationTests | HTTP contracts, authentication, and database behavior with SQL Server |

## License

The code is available under the [Apache License 2.0](LICENSE). You may use, change and share it, as long as you keep the license and the [credit to the author](NOTICE).
