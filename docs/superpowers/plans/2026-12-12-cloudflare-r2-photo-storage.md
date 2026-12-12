# Cloudflare R2 / S3-Compatible Receipt Photo Storage Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Move stored receipt photos out of PostgreSQL `bytea` into an `IReceiptPhotoStore` abstraction backed by Cloudflare R2 / S3-compatible object storage (`AWSSDK.S3`) in production and a zero-config local filesystem store in development/tests, with upload normalization and a Postgres-triggered durable deletion outbox.

**Architecture:** Replaces `ReceiptPhotos.Bytes` with an opaque immutable `StorageKey` (`receipt-photos/{guid:N}`) and `SizeBytes` (`bigint`), keeping existing `/restapi/expenses/{id}/photos` and `/restapi/receipt-photos/{id}` HTTP contracts and Blazor UI intact while adding `X-Content-Type-Options: nosniff`. A PostgreSQL `AFTER DELETE ON "ReceiptPhotos"` trigger atomically records deleted keys in `PendingPhotoDeletions` inside the same transaction across all delete/cascade paths, and a `BackgroundService` (`PhotoDeletionWorker` + `PhotoDeletionProcessor`) claims due rows via `FOR UPDATE SKIP LOCKED` leases and deletes objects outside any DB transaction with exponential backoff.

**Tech Stack:** .NET 10 / ASP.NET Core Minimal API, EF Core 10 + Npgsql (PostgreSQL 16), `AWSSDK.S3` (Apache 2.0), existing `SkiaSharp` (`ReceiptImageNormalizer`), xUnit + Testcontainers.

**Spec:** [docs/superpowers/specs/2026-12-12-cloudflare-r2-photo-storage-design.md](../specs/2026-12-12-cloudflare-r2-photo-storage-design.md)

## Global Constraints

- `BillsMinimalApi.Contracts` stays 100% dependency-free (no changes needed to `Contracts` in this plan).
- Credentials (`R2_ACCESS_KEY_ID`, `R2_SECRET_ACCESS_KEY`) are read ONLY from `Environment.GetEnvironmentVariable(...)` (via injectable delegate for unit tests), never `IConfiguration` or `appsettings.json`, and never logged.
- Cloudflare R2 SDK compatibility: `S3ReceiptPhotoStore` must configure `AuthenticationRegion` (default `"auto"`), `ForcePathStyle` (default `true`), `RequestChecksumCalculation = WHEN_REQUIRED`, `ResponseChecksumValidation = WHEN_REQUIRED`, and per-request `DisablePayloadSigning = true` + `DisableDefaultChecksumValidation = true` on `PutObjectRequest`.
- Never hold a PostgreSQL transaction open while making external HTTP calls to R2/S3.
- Privacy & logs: never log credentials, endpoints/bucket URLs, or exception messages that can echo request details — only photo IDs, opaque storage keys, counts, attempt numbers, and exception types.
- `LocalFileReceiptPhotoStore` must strictly reject path traversal keys (`..`, leading `/`, `\`, or any path resolving outside the configured root directory).
- Missing objects on read return HTTP `404 Not Found`; transient storage failures on upload or read return HTTP `503 Service Unavailable` (`ProblemDetails`, never HTTP `500`); caller cancellation (`cancellationToken.IsCancellationRequested`) propagates `OperationCanceledException`.
- Existing Blazor UI (`ExpenseForm.razor`, `ReceiptScanSheet.razor`) stays untouched; Blazor's `/receipt-photo/{id}` proxy only adds `X-Content-Type-Options: nosniff`.
- Git discipline: branch `r2-photo-storage` off `main`; plain single-sentence commit messages (no `feat:` prefix); explicit `git add <paths>` and `git commit -m "..." -- <paths>`; never stage or touch `docs/mobile-layout-follow-up.md` or `overview.png`.
- Verification commands (repo root):
  - `dotnet test tests/BillsMinimalApi.UnitTests`
  - `dotnet test tests/BillsMinimalApi.Tests` (Docker required)
  - `dotnet build bills-frontend/BillsFrontEndBlazor --no-incremental` (0 warnings)

## Review Focus

1. **Path traversal on `LocalFileReceiptPhotoStore`** — keys like `../escape`, `/etc/passwd`, `a\b`, or blank keys must throw `ArgumentException` and never read, write, or delete outside the root directory — pinned in Task 1 (`Path_traversal_and_invalid_keys_are_rejected`).
2. **Cloudflare R2 S3 SDK flags & env-only credential isolation** — `S3ReceiptPhotoStore` must set `DisablePayloadSigning = true` and `DisableDefaultChecksumValidation = true` on `PutObjectRequest`, dispose `GetObjectResponse` when the returned stream is disposed, and `PhotoStorageSetup` must ignore credentials in `IConfiguration` and fail fast on invalid/missing R2 config or non-HTTPS endpoint outside Development — pinned in Task 1 (`Put_sets_r2_compatibility_flags_and_read_disposes_response_and_maps_missing_to_null`, `AddPhotoStorage_wires_local_r2_ignores_icfg_secrets_and_fails_fast_on_invalid_config`).
3. **Mid-batch upload failure rollback & read error mapping** — if storing photo 2 of 2 fails, photo 1's already-stored object must be deleted and zero DB rows written (`503`); missing object on read returns `404` and storage exception on read returns `503` without leaking internal details — pinned in Task 3 (`Upload_storage_failure_rolls_back_earlier_objects_and_returns_503`, `Read_missing_object_returns_404_and_storage_failure_returns_503_without_leaking_details`).
4. **Cascade delete orphan prevention across all 3 delete paths & retry recovery** — single photo delete, expense delete cascade, and last-member space delete cascade must each fire the Postgres `AFTER DELETE` trigger into `PendingPhotoDeletions`; draining removes the backing file and clears the outbox row, and a transient `DeleteAsync` failure increments `Attempts` with backoff and succeeds on retry — pinned in Task 3 (`All_three_delete_paths_enqueue_outbox_and_drain_removes_backing_files`, `Transient_delete_failure_backs_off_and_succeeds_on_retry`).
5. **Move expense across spaces & real-image upload normalization** — moving an expense between spaces preserves the exact same opaque `StorageKey`, inserts zero `PendingPhotoDeletions` rows, and serves the photo with `X-Content-Type-Options: nosniff`; uploading a real oversized PNG / EXIF-rotated JPEG stores an upright `<= 1600px` `image/jpeg` with accurate `SizeBytes` — pinned in Task 3 (`Move_expense_preserves_storage_key_with_zero_deletions_and_serves_nosniff`, `Real_oversized_and_exif_rotated_uploads_are_normalized_and_recorded_with_size_bytes`).

## File Structure

- **Create:**
  - `BillsMinimalApi/Photos/IReceiptPhotoStore.cs` — `IReceiptPhotoStore` interface (`PutAsync`, `OpenReadAsync`, `DeleteAsync`)
  - `BillsMinimalApi/Photos/PhotoStorageKeys.cs` — opaque immutable key generator (`receipt-photos/{guid:N}`) and safe-key validator
  - `BillsMinimalApi/Photos/PhotoStorageOptions.cs` — `PhotoStorage` config section (`Provider`, `LocalPath`, `Endpoint`, `Bucket`, `Region`, `ForcePathStyle`, env var constants)
  - `BillsMinimalApi/Photos/LocalFileReceiptPhotoStore.cs` — atomic local filesystem `IReceiptPhotoStore` with strict root-containment validation
  - `BillsMinimalApi/Photos/S3ReceiptPhotoStore.cs` — `AWSSDK.S3` R2-compatible `IReceiptPhotoStore` + `S3ObjectStream` response-disposing wrapper
  - `BillsMinimalApi/Photos/PhotoDeletionSignal.cs` — lightweight single-slot wakeup signal (`Channel<bool>` bounded capacity 1) for immediate outbox draining
  - `BillsMinimalApi/Photos/PhotoDeletionBackoff.cs` — pure exponential backoff calculation (`30s * 2^(attempts-1)`, capped at `1h`)
  - `BillsMinimalApi/Photos/PhotoDeletionProcessor.cs` — atomic `FOR UPDATE SKIP LOCKED` lease claim + outside-transaction `DeleteAsync` + delete/backoff update (`DrainOnceAsync`)
  - `BillsMinimalApi/Photos/PhotoDeletionWorker.cs` — `BackgroundService` waking on `PhotoDeletionSignal` or 30s fallback timer
  - `BillsMinimalApi/Photos/PhotoStorageSetup.cs` — DI registration (`AddPhotoStorage`) with fail-fast startup validation and env-only credentials
  - `BillsMinimalApi/Models/PendingPhotoDeletion.cs` — outbox entity (`Id`, `StorageKey`, `EnqueuedAt`, `NextAttemptAt`, `Attempts`)
  - `BillsMinimalApi/Migrations/<timestamp>_MoveReceiptPhotosToObjectStorage.cs` (+ `.Designer.cs`) — drops `Bytes`, adds `StorageKey` + `SizeBytes`, creates `PendingPhotoDeletions` + `AFTER DELETE` trigger
  - Unit tests (`tests/BillsMinimalApi.UnitTests/`): `LocalFileReceiptPhotoStoreTests.cs`, `S3ReceiptPhotoStoreTests.cs`, `PhotoStorageSetupTests.cs`, `PhotoDeletionBackoffTests.cs`
  - Integration tests (`tests/BillsMinimalApi.Tests/`): `ReceiptPhotoObjectStorageTests.cs`
- **Modify:**
  - `BillsMinimalApi/BillsMinimalApi.csproj` — add `AWSSDK.S3`
  - `BillsMinimalApi/Models/ReceiptPhoto.cs` — replace `byte[] Bytes` with `string StorageKey` and `long SizeBytes`
  - `BillsMinimalApi/Data/AppDbContext.cs` — add `DbSet<PendingPhotoDeletion>`, update `ReceiptPhoto` mapping (`StorageKey` unique index, `SizeBytes > 0` check), configure `PendingPhotoDeletion` index
  - `BillsMinimalApi/Endpoints/ReceiptPhotoEndpoints.cs` — normalize on upload, upload to `IReceiptPhotoStore` with rollback cleanup, stream on `GET` with `404`/`503`/`nosniff`, notify `PhotoDeletionSignal` on `DELETE`
  - `BillsMinimalApi/Endpoints/ExpenseEndpoints.cs` — call `PhotoDeletionSignal.Notify()` after expense delete commits
  - `BillsMinimalApi/Endpoints/SpaceEndpoints.cs` — call `PhotoDeletionSignal.Notify()` when `DeletedSpace == true`
  - `BillsMinimalApi/Program.cs` — register `builder.Services.AddPhotoStorage(builder.Configuration, builder.Environment)`
  - `bills-frontend/BillsFrontEndBlazor/Program.cs` — set `X-Content-Type-Options: nosniff` on `/receipt-photo/{id}`
  - `tests/BillsMinimalApi.Tests/PostgresApiFixture.cs` — force `PhotoStorage__Provider=Local` with isolated per-run temp directory; truncate `PendingPhotoDeletions` + wipe temp dir in `ResetAsync`; delete temp dir in `DisposeAsync`
  - `tests/BillsMinimalApi.Tests/SpaceMigrationAndScopingTests.cs` — verify `AddSpaces` `ReceiptPhotos.SpaceId` backfill before applying `MoveReceiptPhotosToObjectStorage`
  - `BillsMinimalApi/appsettings.json`, `docker-compose.yml`, `README.md`, `BillsMinimalApi/README.md`

---

### Task 1: Object Storage Seam, Local & R2/S3 Stores, Backoff & Setup (`BillsMinimalApi/Photos/`)

**Files:**
- Modify: `BillsMinimalApi/BillsMinimalApi.csproj`
- Create: `BillsMinimalApi/Photos/IReceiptPhotoStore.cs`
- Create: `BillsMinimalApi/Photos/PhotoStorageKeys.cs`
- Create: `BillsMinimalApi/Photos/PhotoStorageOptions.cs`
- Create: `BillsMinimalApi/Photos/LocalFileReceiptPhotoStore.cs`
- Create: `BillsMinimalApi/Photos/S3ReceiptPhotoStore.cs`
- Create: `BillsMinimalApi/Photos/PhotoDeletionSignal.cs`
- Create: `BillsMinimalApi/Photos/PhotoDeletionBackoff.cs`
- Create: `BillsMinimalApi/Photos/PhotoStorageSetup.cs`
- Test: `tests/BillsMinimalApi.UnitTests/LocalFileReceiptPhotoStoreTests.cs`
- Test: `tests/BillsMinimalApi.UnitTests/S3ReceiptPhotoStoreTests.cs`
- Test: `tests/BillsMinimalApi.UnitTests/PhotoStorageSetupTests.cs`
- Test: `tests/BillsMinimalApi.UnitTests/PhotoDeletionBackoffTests.cs`

**Interfaces:**
- Consumes: `AWSSDK.S3` (`IAmazonS3`, `AmazonS3Client`, `AmazonS3Config`, `BasicAWSCredentials`, `PutObjectRequest`, `GetObjectResponse`, `DeleteObjectRequest`, `AmazonS3Exception`, `RequestChecksumCalculation`, `ResponseChecksumValidation`)
- Produces:
  - `IReceiptPhotoStore`:
    - `Task PutAsync(string storageKey, ReadOnlyMemory<byte> bytes, string contentType, CancellationToken cancellationToken)`
    - `Task<Stream?> OpenReadAsync(string storageKey, CancellationToken cancellationToken)`
    - `Task DeleteAsync(string storageKey, CancellationToken cancellationToken)`
  - `PhotoStorageKeys`:
    - `public static string NewKey()` → `$"receipt-photos/{Guid.NewGuid():N}"`
    - `public static string Validate(string storageKey)` (throws `ArgumentException` on null/whitespace, leading `/`, `\`, `..` segments, or control/invalid chars)
  - `PhotoStorageOptions`:
    - `public const string SectionName = "PhotoStorage";`
    - `public const string AccessKeyVariable = "R2_ACCESS_KEY_ID";`
    - `public const string SecretKeyVariable = "R2_SECRET_ACCESS_KEY";`
    - `Provider` (`"Local"`), `LocalPath` (`"data/receipt-photos"`), `Endpoint` (`""`), `Bucket` (`""`), `Region` (`"auto"`), `ForcePathStyle` (`true`)
  - `LocalFileReceiptPhotoStore(string rootDirectory) : IReceiptPhotoStore`
  - `S3ReceiptPhotoStore(IAmazonS3 s3, string bucket) : IReceiptPhotoStore`
  - `PhotoDeletionSignal`: `public void Notify()`, `public ValueTask WaitAsync(TimeSpan timeout, CancellationToken cancellationToken)`
  - `PhotoDeletionBackoff`: `public static readonly TimeSpan InitialDelay = TimeSpan.FromSeconds(30);`, `public static readonly TimeSpan MaxDelay = TimeSpan.FromHours(1);`, `public static TimeSpan ComputeDelay(int attempts)`
  - `PhotoStorageSetup`:
    - `public static IServiceCollection AddPhotoStorage(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)`
    - `internal static IServiceCollection AddPhotoStorage(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment, Func<string, string?> getEnvironmentVariable)`
    - `internal static AmazonS3Config BuildS3Config(PhotoStorageOptions options)`

- [ ] **Step 1: Add `AWSSDK.S3` package to `BillsMinimalApi/BillsMinimalApi.csproj`**

Add latest stable `AWSSDK.S3` (`dotnet add BillsMinimalApi/BillsMinimalApi.csproj package AWSSDK.S3`). Verify `dotnet restore` succeeds cleanly with 0 C# compiler warnings.

- [ ] **Step 2: Write failing unit tests in `LocalFileReceiptPhotoStoreTests.cs`, `S3ReceiptPhotoStoreTests.cs`, `PhotoStorageSetupTests.cs`, and `PhotoDeletionBackoffTests.cs`**

Cover:
- `LocalFileReceiptPhotoStoreTests`:
  - `Round_trip_put_read_overwrite_and_idempotent_delete` (uses unique temp dir cleaned in `Dispose`; verifies put → read exact bytes, overwrite replaces atomically with zero `.tmp` leftovers, delete removes file, missing key returns `null` on `OpenReadAsync` and succeeds on `DeleteAsync`).
  - `Path_traversal_and_invalid_keys_are_rejected` *(Review Focus #1 — tests `""`, `"   "`, `"../escape.jpg"`, `"receipt-photos/../../escape"`, `"/etc/passwd"`, `"receipt-photos\\a.jpg"` across `PutAsync`, `OpenReadAsync`, and `DeleteAsync` → all throw `ArgumentException` and never touch files outside root)*.
- `S3ReceiptPhotoStoreTests` (using a hand-rolled `StubAmazonS3 : IAmazonS3` or thin subclass overriding `PutObjectAsync`, `GetObjectAsync`, `DeleteObjectAsync` — no mocking framework):
  - `Put_sets_r2_compatibility_flags_and_read_disposes_response_and_maps_missing_to_null` *(Review Focus #2 — verifies `PutObjectRequest` sets `BucketName`, `Key`, `ContentType`, `DisablePayloadSigning == true`, `DisableDefaultChecksumValidation == true`, and exact bytes in `InputStream`; verifies `OpenReadAsync` returns exact bytes and disposing the stream disposes the underlying `GetObjectResponse`; verifies `AmazonS3Exception` with `StatusCode == HttpStatusCode.NotFound` or `ErrorCode == "NoSuchKey"` maps to `null` on `OpenReadAsync` and succeeds on `DeleteAsync`; verifies non-404 `AmazonS3Exception` propagates)*.
- `PhotoStorageSetupTests`:
  - `AddPhotoStorage_wires_local_r2_ignores_icfg_secrets_and_fails_fast_on_invalid_config` *(Review Focus #2 — verifies: (a) omitted config defaults to `LocalFileReceiptPhotoStore` resolved against `ContentRootPath`; (b) `Provider = "R2"` and `"S3"` (case-insensitive) + `Endpoint = "https://acct.r2.cloudflarestorage.com"` + `Bucket = "receipts"` + env `R2_ACCESS_KEY_ID` & `R2_SECRET_ACCESS_KEY` resolves `S3ReceiptPhotoStore` and `BuildS3Config` produces `AuthenticationRegion == "auto"`, `ForcePathStyle == true`, `RequestChecksumCalculation == RequestChecksumCalculation.WHEN_REQUIRED`, `ResponseChecksumValidation == ResponseChecksumValidation.WHEN_REQUIRED`; (c) placing `R2_ACCESS_KEY_ID` / `R2_SECRET_ACCESS_KEY` in `IConfiguration` while env is empty throws `InvalidOperationException`; (d) unknown/blank `Provider`, missing `Bucket`, missing/invalid `Endpoint`, or `http://` endpoint when `IsDevelopment() == false` each throw `InvalidOperationException` at registration time; (e) `http://localhost:9000` is allowed when `IsDevelopment() == true`)*.
- `PhotoDeletionBackoffTests`:
  - `ComputeDelay_doubles_from_30s_and_caps_at_one_hour` (asserts attempts `1 -> 30s`, `2 -> 60s`, `3 -> 120s`, `7 -> 1920s`, `8 -> 3600s`, `20 -> 3600s`, `<= 0 -> 30s`).

- [ ] **Step 3: Run focused unit tests to verify RED**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~LocalFileReceiptPhotoStoreTests|FullyQualifiedName~S3ReceiptPhotoStoreTests|FullyQualifiedName~PhotoStorageSetupTests|FullyQualifiedName~PhotoDeletionBackoffTests"`
Expected: FAIL (types do not exist).

- [ ] **Step 4: Implement the `BillsMinimalApi/Photos/` files**

Key details:
- `LocalFileReceiptPhotoStore`: normalize `rootDirectory` with `Path.GetFullPath` + trailing separator; validate `storageKey` via `PhotoStorageKeys.Validate(storageKey)`, combine and verify `Path.GetFullPath(fullPath).StartsWith(rootWithSep, StringComparison.Ordinal)`. On `PutAsync`, ensure parent directory exists, write to `{fullPath}.{Guid.NewGuid():N}.tmp`, then `File.Move(tmp, fullPath, overwrite: true)` (cleaning up `tmp` in `catch` if writing/moving fails).
- `S3ReceiptPhotoStore`: wrap `GetObjectResponse` + `response.ResponseStream` in a `sealed class S3ObjectStream : Stream` delegating `Read`/`ReadAsync`/properties and disposing both stream and response in `Dispose(bool)` and `DisposeAsync()`.
- `PhotoDeletionSignal`: wrap `Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite })`. `Notify()` calls `TryWrite(true)`. `WaitAsync(timeout, ct)` links a `CancellationTokenSource` with `CancelAfter(timeout)` and awaits `_channel.Reader.WaitToReadAsync(linked.Token)` draining available items; catches `OperationCanceledException` when timeout fired and `!ct.IsCancellationRequested`.
- `PhotoStorageSetup`: registers `PhotoStorageOptions`, `PhotoDeletionSignal`, and `IReceiptPhotoStore` (either `LocalFileReceiptPhotoStore` or `IAmazonS3` + `S3ReceiptPhotoStore`). (Task 2 will register `PhotoDeletionProcessor` and `PhotoDeletionWorker` inside `PhotoStorageSetup` once `PendingPhotoDeletion` is on `AppDbContext`.)

- [ ] **Step 5: Run unit tests & Blazor build to verify GREEN**

Run: `dotnet test tests/BillsMinimalApi.UnitTests` and `dotnet build bills-frontend/BillsFrontEndBlazor`
Expected: ALL unit tests PASS, 0 C# compiler warnings.

- [ ] **Step 6: Commit**

```bash
git add BillsMinimalApi/BillsMinimalApi.csproj BillsMinimalApi/Photos/ tests/BillsMinimalApi.UnitTests/LocalFileReceiptPhotoStoreTests.cs tests/BillsMinimalApi.UnitTests/S3ReceiptPhotoStoreTests.cs tests/BillsMinimalApi.UnitTests/PhotoStorageSetupTests.cs tests/BillsMinimalApi.UnitTests/PhotoDeletionBackoffTests.cs
git commit -m "Add IReceiptPhotoStore seam with local disk and Cloudflare R2 S3 implementations, backoff math, and setup" -- BillsMinimalApi/BillsMinimalApi.csproj BillsMinimalApi/Photos/ tests/BillsMinimalApi.UnitTests/LocalFileReceiptPhotoStoreTests.cs tests/BillsMinimalApi.UnitTests/S3ReceiptPhotoStoreTests.cs tests/BillsMinimalApi.UnitTests/PhotoStorageSetupTests.cs tests/BillsMinimalApi.UnitTests/PhotoDeletionBackoffTests.cs
```

---

### Task 2: Database Cutover, Outbox Trigger & Worker, Endpoints, Blazor `nosniff`, and Test Fixture Isolation

**Files:**
- Modify: `BillsMinimalApi/Models/ReceiptPhoto.cs`
- Create: `BillsMinimalApi/Models/PendingPhotoDeletion.cs`
- Modify: `BillsMinimalApi/Data/AppDbContext.cs`
- Create: `BillsMinimalApi/Migrations/<timestamp>_MoveReceiptPhotosToObjectStorage.cs` (+ `.Designer.cs`) & update `AppDbContextModelSnapshot.cs`
- Create: `BillsMinimalApi/Photos/PhotoDeletionProcessor.cs`
- Create: `BillsMinimalApi/Photos/PhotoDeletionWorker.cs`
- Modify: `BillsMinimalApi/Photos/PhotoStorageSetup.cs`
- Modify: `BillsMinimalApi/Program.cs`
- Modify: `BillsMinimalApi/Endpoints/ReceiptPhotoEndpoints.cs`
- Modify: `BillsMinimalApi/Endpoints/ExpenseEndpoints.cs`
- Modify: `BillsMinimalApi/Endpoints/SpaceEndpoints.cs`
- Modify: `bills-frontend/BillsFrontEndBlazor/Program.cs`
- Modify: `tests/BillsMinimalApi.Tests/PostgresApiFixture.cs`
- Modify: `tests/BillsMinimalApi.Tests/SpaceMigrationAndScopingTests.cs`

**Interfaces:**
- Consumes: Task 1 (`IReceiptPhotoStore`, `PhotoStorageKeys`, `PhotoDeletionSignal`, `PhotoDeletionBackoff`, `PhotoStorageSetup`), existing `ReceiptImageNormalizer.Normalize`
- Produces:
  - `ReceiptPhoto`: `StorageKey` (`string`), `SizeBytes` (`long`), no `Bytes`
  - `PendingPhotoDeletion`: `Id` (`long`), `StorageKey` (`string`), `EnqueuedAt` (`DateTime`), `NextAttemptAt` (`DateTime`), `Attempts` (`int`)
  - `PhotoDeletionProcessor(IServiceScopeFactory scopeFactory, IReceiptPhotoStore store, TimeProvider time, ILogger<PhotoDeletionProcessor> logger)`:
    - `public const int BatchSize = 20;`
    - `public static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(5);`
    - `public Task<int> DrainOnceAsync(CancellationToken cancellationToken)` (claims up to `BatchSize` due rows atomically with `FOR UPDATE SKIP LOCKED`, deletes outside any DB transaction, deletes outbox row on success or updates `NextAttemptAt` via `PhotoDeletionBackoff.ComputeDelay(attempts)` on failure, returns number of rows claimed)
  - `PhotoDeletionWorker(PhotoDeletionProcessor processor, PhotoDeletionSignal signal, ILogger<PhotoDeletionWorker> logger) : BackgroundService`
  - `PostgresApiFixture.PhotoStorageDirectory` (`public string PhotoStorageDirectory { get; }`) for Task 3 integration assertions

- [ ] **Step 1: Update `ReceiptPhoto.cs`, create `PendingPhotoDeletion.cs`, and configure both in `AppDbContext.cs`**

In `ReceiptPhoto.cs`: replace `byte[] Bytes` with `public string StorageKey { get; set; } = string.Empty;` and `public long SizeBytes { get; set; }`.
In `PendingPhotoDeletion.cs`: define `Id`, `StorageKey`, `EnqueuedAt`, `NextAttemptAt`, `Attempts`.
In `AppDbContext.cs`:
- Add `public DbSet<PendingPhotoDeletion> PendingPhotoDeletions => Set<PendingPhotoDeletion>();`
- For `ReceiptPhoto`: replace `Bytes` config with `StorageKey` (`IsRequired()`, `HasMaxLength(200)`), unique index `IX_ReceiptPhotos_StorageKey`, `SizeBytes` (`IsRequired()`), and check constraint `CK_ReceiptPhotos_SizeBytes` (`"SizeBytes" > 0`).
- For `PendingPhotoDeletion`: `StorageKey` (`IsRequired()`, `HasMaxLength(200)`), `EnqueuedAt` & `NextAttemptAt` (`IsRequired()`, `HasConversion(UtcConverter)`), `Attempts` (`IsRequired()`, `HasDefaultValue(0)`), index `IX_PendingPhotoDeletions_NextAttemptAt` on `(p.NextAttemptAt, p.Id)`. Note: NOT space-scoped (no query filter).

- [ ] **Step 2: Generate EF Core migration `MoveReceiptPhotosToObjectStorage` and add pre-launch cutover SQL + Postgres `AFTER DELETE` trigger**

Run `dotnet ef migrations add MoveReceiptPhotosToObjectStorage --project BillsMinimalApi` (using `BypassSandbox: true`).
Edit the generated `Up()` method so that:
1. Before dropping `"Bytes"` and adding non-null `"StorageKey"` / `"SizeBytes"`, it executes `migrationBuilder.Sql("DELETE FROM \"ReceiptPhotos\";");` (clean pre-launch cutover).
2. Creates `"PendingPhotoDeletions"` and its index, drops `"Bytes"`, adds `"StorageKey"` + unique index and `"SizeBytes"` + check constraint.
3. Creates `enqueue_receipt_photo_deletion()` function and `trg_receipt_photos_enqueue_deletion` `AFTER DELETE ON "ReceiptPhotos" FOR EACH ROW` trigger (matching Spec §5.2 verbatim).
4. In `Down()`: drops trigger and function first, drops `"PendingPhotoDeletions"`, removes `"StorageKey"` / `"SizeBytes"`, and restores `"Bytes"`.

- [ ] **Step 3: Implement `PhotoDeletionProcessor.cs`, `PhotoDeletionWorker.cs`, and register them in `PhotoStorageSetup.cs` and `Program.cs`**

- `PhotoDeletionProcessor.DrainOnceAsync(CancellationToken ct)`:
  - Opens a scope, gets `AppDbContext`, runs ONE atomic claim query (using `NpgsqlConnection` or `SqlQueryRaw` with `UPDATE "PendingPhotoDeletions" SET "Attempts" = "Attempts" + 1, "NextAttemptAt" = @leaseUntil WHERE "Id" IN (SELECT "Id" FROM "PendingPhotoDeletions" WHERE "NextAttemptAt" <= @now ORDER BY "NextAttemptAt", "Id" LIMIT @batchSize FOR UPDATE SKIP LOCKED) RETURNING "Id", "StorageKey", "Attempts"`), and immediately finishes the DB call before touching `_store`.
  - For each claimed item, calls `await _store.DeleteAsync(item.StorageKey, ct)` outside any transaction:
    - On success: opens a fresh `ExecuteDeleteAsync` (`Where(d => d.Id == item.Id)`).
    - On non-cancellation exception (`catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)`): computes `nextAttempt = _time.GetUtcNow().UtcDateTime + PhotoDeletionBackoff.ComputeDelay(item.Attempts)`, updates `NextAttemptAt` for `item.Id`, and logs warning `"Photo deletion failed for key {StorageKey} (attempt {Attempts}): {ExceptionType}"` (never credentials/endpoints/exception message).
  - Returns `claimed.Count`.
- `PhotoDeletionWorker`: loops until `stoppingToken.IsCancellationRequested`, draining batches while `claimed >= PhotoDeletionProcessor.BatchSize`, catching unexpected non-cancellation loop errors with warning log (exception type only), then awaiting `_signal.WaitAsync(TimeSpan.FromSeconds(30), stoppingToken)`.
- `PhotoStorageSetup.AddPhotoStorage`: also registers `services.AddSingleton<PhotoDeletionProcessor>()` and `services.AddHostedService<PhotoDeletionWorker>()`.
- `Program.cs`: calls `builder.Services.AddPhotoStorage(builder.Configuration, builder.Environment);` right after `AddReceiptReading`.

- [ ] **Step 4: Update `ReceiptPhotoEndpoints.cs`, `ExpenseEndpoints.cs`, `SpaceEndpoints.cs`, and Blazor `/receipt-photo/{id}` proxy**

- `ReceiptPhotoEndpoints.cs`:
  - Add `public const string NoSniff = "nosniff";` and `public const string StorageUnavailableMessage = "Photo storage is temporarily unavailable — try again.";`.
  - `POST /restapi/expenses/{id}/photos`:
    1. Validate files, verify expense exists & `BillId is null`, check free positions.
    2. Normalize each uploaded file via `ReceiptImageNormalizer.Normalize(new ReceiptImage(normalizedType, rawBytes))`, generating `PhotoStorageKeys.NewKey()`.
    3. Upload each normalized photo to `IReceiptPhotoStore.PutAsync(key, normalized.Bytes, normalized.ContentType, ct)`.
       - If caller cancels (`ct.IsCancellationRequested`): best-effort cleanup already-uploaded keys (short timeout, `CancellationToken.None`), rethrow.
       - If storage throws non-cancellation error: best-effort cleanup already-uploaded keys, log warning (exception type only), return `Results.Problem(StorageUnavailableMessage, statusCode: StatusCodes.Status503ServiceUnavailable)`.
    4. Add `ReceiptPhoto` entities (`ExpenseId`, `Position`, `ContentType = normalized.ContentType`, `StorageKey = key`, `SizeBytes = normalized.Bytes.Length`) and `SaveChangesAsync`.
    5. If `SaveChangesAsync` fails (`UniqueViolation`/`ForeignKeyViolation` or any other exception): clean up every uploaded key (`store.DeleteAsync` best-effort; for any key whose delete fails, best-effort insert a `PendingPhotoDeletion` row using a cleared tracker or raw SQL + `signal.Notify()`), then return `409 Conflict` (for `UniqueViolation`/`ForeignKeyViolation`) or rethrow.
  - `GET /restapi/receipt-photos/{id}`:
    - Select `{ p.ContentType, p.StorageKey }`. Missing row → `404`.
    - Call `store.OpenReadAsync(photo.StorageKey, ct)`:
      - `null` → log warning `"Receipt photo {PhotoId} missing from storage"`, return `404`.
      - Non-cancellation exception → log warning `"Receipt photo {PhotoId} could not be read: {ExceptionType}"`, return `Results.Problem(StorageUnavailableMessage, statusCode: StatusCodes.Status503ServiceUnavailable)`.
    - Set `http.Response.Headers.CacheControl = CacheControl;` and `http.Response.Headers.XContentTypeOptions = NoSniff;`, return `Results.Stream(stream, photo.ContentType)`.
  - `DELETE /restapi/receipt-photos/{id}`: after `ExecuteDeleteAsync` returns `> 0`, call `deletionSignal.Notify()`.
- `ExpenseEndpoints.cs`: inject `PhotoDeletionSignal deletionSignal` into `DELETE /{id:long}` and call `deletionSignal.Notify()` after deleting an expense (both personal and shared commit paths).
- `SpaceEndpoints.cs`: inject `PhotoDeletionSignal deletionSignal` into `POST /{id:long}/leave` and call `deletionSignal.Notify()` when `outcome.DeletedSpace` is true.
- `bills-frontend/BillsFrontEndBlazor/Program.cs`: on `GET /receipt-photo/{id:long}`, set `http.Response.Headers.XContentTypeOptions = "nosniff";` alongside `CacheControl`.

- [ ] **Step 5: Update `PostgresApiFixture.cs` and `SpaceMigrationAndScopingTests.cs`**

- `PostgresApiFixture.cs`:
  - Generate unique temp directory `PhotoStorageDirectory = Path.Combine(Path.GetTempPath(), $"bills-api-photos-{Guid.NewGuid():N}")`.
  - In `InitializeAsync` (before constructing `WebApplicationFactory<Program>`): set `Environment.SetEnvironmentVariable("PhotoStorage__Provider", "Local")` and `Environment.SetEnvironmentVariable("PhotoStorage__LocalPath", PhotoStorageDirectory)` so tests never touch real R2 even if `R2_ACCESS_KEY_ID` is exported on the host.
  - In `ResetAsync`: add `"PendingPhotoDeletions"` to the `TRUNCATE ... RESTART IDENTITY CASCADE` statement, and clear files inside `PhotoStorageDirectory` (if directory exists).
  - In `DisposeAsync`: delete `PhotoStorageDirectory` recursively (best-effort) after disposing `_factory`.
- `SpaceMigrationAndScopingTests.cs`:
  - Migrate first to `"20261211184225_AddSpaces"` and assert via raw SQL (`SELECT "SpaceId" AS "Value" FROM "ReceiptPhotos" WHERE "ExpenseId" = ...`) that `AddSpaces` backfilled `ReceiptPhotos.SpaceId` to the user's Personal space.
  - Then call `await migrator.MigrateAsync()` to apply all subsequent migrations (`AddSplitsAndSettlements` and `MoveReceiptPhotosToObjectStorage`), and run all remaining assertions (`user`, `space`, `paidBill`, `unpaidBill`, `autopaySeries`, `manualSeries`, `expense`) plus verify `ReceiptPhotos` has `"StorageKey"` and `"SizeBytes"` cleanly migrated.

- [ ] **Step 6: Run full unit tests, full integration tests, and Blazor build to verify GREEN**

Run:
- `dotnet test tests/BillsMinimalApi.UnitTests`
- `dotnet test tests/BillsMinimalApi.Tests`
- `dotnet build bills-frontend/BillsFrontEndBlazor --no-incremental`
Expected: ALL existing unit + integration tests PASS, 0 C# compiler warnings.

- [ ] **Step 7: Commit**

```bash
git add BillsMinimalApi/Models/ReceiptPhoto.cs BillsMinimalApi/Models/PendingPhotoDeletion.cs BillsMinimalApi/Data/AppDbContext.cs BillsMinimalApi/Migrations/ BillsMinimalApi/Photos/PhotoDeletionProcessor.cs BillsMinimalApi/Photos/PhotoDeletionWorker.cs BillsMinimalApi/Photos/PhotoStorageSetup.cs BillsMinimalApi/Program.cs BillsMinimalApi/Endpoints/ReceiptPhotoEndpoints.cs BillsMinimalApi/Endpoints/ExpenseEndpoints.cs BillsMinimalApi/Endpoints/SpaceEndpoints.cs bills-frontend/BillsFrontEndBlazor/Program.cs tests/BillsMinimalApi.Tests/PostgresApiFixture.cs tests/BillsMinimalApi.Tests/SpaceMigrationAndScopingTests.cs
git commit -m "Move receipt photos to object storage with Postgres deletion outbox trigger, background worker, and nosniff header" -- BillsMinimalApi/Models/ReceiptPhoto.cs BillsMinimalApi/Models/PendingPhotoDeletion.cs BillsMinimalApi/Data/AppDbContext.cs BillsMinimalApi/Migrations/ BillsMinimalApi/Photos/PhotoDeletionProcessor.cs BillsMinimalApi/Photos/PhotoDeletionWorker.cs BillsMinimalApi/Photos/PhotoStorageSetup.cs BillsMinimalApi/Program.cs BillsMinimalApi/Endpoints/ReceiptPhotoEndpoints.cs BillsMinimalApi/Endpoints/ExpenseEndpoints.cs BillsMinimalApi/Endpoints/SpaceEndpoints.cs bills-frontend/BillsFrontEndBlazor/Program.cs tests/BillsMinimalApi.Tests/PostgresApiFixture.cs tests/BillsMinimalApi.Tests/SpaceMigrationAndScopingTests.cs
```

---

### Task 3: End-to-End Integration Tests for Object Storage, Normalization, Rollback & Outbox (`ReceiptPhotoObjectStorageTests`)

**Files:**
- Create: `tests/BillsMinimalApi.Tests/ReceiptPhotoObjectStorageTests.cs`

**Interfaces:**
- Consumes: Task 1 (`IReceiptPhotoStore`, `LocalFileReceiptPhotoStore`), Task 2 (`PhotoDeletionProcessor`, `PhotoDeletionWorker`, `PostgresApiFixture.PhotoStorageDirectory`, `ReceiptPhotoEndpoints.NoSniff`, `ReceiptPhotoEndpoints.StorageUnavailableMessage`)
- Produces: Comprehensive integration test coverage pinning Review Focus #3, #4, and #5.

- [ ] **Step 1: Write integration tests in `tests/BillsMinimalApi.Tests/ReceiptPhotoObjectStorageTests.cs`**

Cover:
- `Real_oversized_and_exif_rotated_uploads_are_normalized_and_recorded_with_size_bytes` *(Review Focus #5 — creates a real 2400×1800 PNG via `SKBitmap`, uploads to `POST /restapi/expenses/{id}/photos`, asserts: stored `ContentType == "image/jpeg"`, `SizeBytes` matches the downloaded byte length and the file on disk in `Fixture.PhotoStorageDirectory`, decoded served image dimensions are `1600×1200`, and `StorageKey` starts with `"receipt-photos/"` and contains neither `SpaceId` nor `ExpenseId`)*.
- `Move_expense_preserves_storage_key_with_zero_deletions_and_serves_nosniff` *(Review Focus #5 — uploads photo to an expense in Personal space, records `StorageKey`, moves expense to a Shared space, asserts: `StorageKey` is identical, `PendingPhotoDeletions` count is `0`, `GET /restapi/receipt-photos/{id}` in the Shared space returns `200`, `Cache-Control: private, no-cache`, and `X-Content-Type-Options: nosniff`)*.
- `Read_missing_object_returns_404_and_storage_failure_returns_503_without_leaking_details` *(Review Focus #3 — (a) deletes backing file directly from `Fixture.PhotoStorageDirectory`, asserts `GET /restapi/receipt-photos/{id}` returns `404` and logs a warning; (b) using a dedicated `WebApplicationFactory` with a failing `IReceiptPhotoStore` whose exception message contains a secret marker `"secret-bucket-leak"`, asserts `GET` returns `503` and neither the HTTP response body nor captured logs contain `"secret-bucket-leak"`)*.
- `Upload_storage_failure_rolls_back_earlier_objects_and_returns_503` *(Review Focus #3 — using a dedicated `WebApplicationFactory` with a custom `IReceiptPhotoStore`: (a) succeeds on `PutAsync` call 1 and throws `IOException` on call 2 → uploads 2 photos, asserts response is `503`, `DeleteAsync` was called for key 1, and `ReceiptPhotos` row count is `0`; (b) deletes the target expense during `PutAsync` so `SaveChangesAsync` hits `ForeignKeyViolation` → asserts response is `409 Conflict`, `DeleteAsync` was called for the uploaded key, and `ReceiptPhotos` row count is `0`)*.
- `All_three_delete_paths_enqueue_outbox_and_drain_removes_backing_files` *(Review Focus #4 — using a dedicated `WebApplicationFactory` with `PhotoDeletionWorker` removed so the outbox is inspected deterministically before draining: tests (a) `DELETE /restapi/receipt-photos/{id}`, (b) `DELETE /restapi/expenses/{id}`, and (c) `POST /restapi/spaces/{id}/leave` by the last member. For each path, verifies the backing file exists before delete, verifies the exact `StorageKey` is present in `PendingPhotoDeletions` immediately after the HTTP call while the backing file is still present, then calls `PhotoDeletionProcessor.DrainOnceAsync` and verifies both the outbox row and the backing file are gone)*.
- `Transient_delete_failure_backs_off_and_succeeds_on_retry` *(Review Focus #4 — using a dedicated `WebApplicationFactory` with `PhotoDeletionWorker` removed and a toggleable failing `IReceiptPhotoStore`: deletes a photo so the trigger enqueues it, calls `DrainOnceAsync` while `DeleteAsync` throws `IOException`, verifies the row remains in `PendingPhotoDeletions` with `Attempts == 1` and `NextAttemptAt > now` and the backing file still exists; then resets `NextAttemptAt` to `now` (or advances `TestClock` past 30s), switches store back to succeeding, calls `DrainOnceAsync`, and verifies both outbox row and backing file are removed)*.

- [ ] **Step 2: Run focused integration tests to verify GREEN**

Run: `dotnet test tests/BillsMinimalApi.Tests --filter FullyQualifiedName~ReceiptPhotoObjectStorageTests`
Expected: 6/6 PASS, 0 C# compiler warnings.

- [ ] **Step 3: Run full integration suite**

Run: `dotnet test tests/BillsMinimalApi.Tests`
Expected: ALL integration tests PASS, 0 failures.

- [ ] **Step 4: Commit**

```bash
git add tests/BillsMinimalApi.Tests/ReceiptPhotoObjectStorageTests.cs
git commit -m "Add integration tests for R2 photo storage seam, upload normalization, rollback, and deletion outbox" -- tests/BillsMinimalApi.Tests/ReceiptPhotoObjectStorageTests.cs
```

---

### Task 4: Configuration, Docker Compose & Documentation (`appsettings.json`, `docker-compose.yml`, READMEs)

**Files:**
- Modify: `BillsMinimalApi/appsettings.json`
- Modify: `docker-compose.yml`
- Modify: `README.md`
- Modify: `BillsMinimalApi/README.md`

**Interfaces:**
- Consumes: Task 1 (`PhotoStorageOptions` section/keys/env vars), Task 2 (`MoveReceiptPhotosToObjectStorage`, `PhotoDeletionWorker`, `X-Content-Type-Options: nosniff`), Task 3 (final verified test counts)
- Produces: Complete deployment config and accurate documentation.

- [ ] **Step 1: Update `BillsMinimalApi/appsettings.json` and `docker-compose.yml`**

- In `BillsMinimalApi/appsettings.json`: add `"PhotoStorage"` section documenting `"Provider": "Local"`, `"LocalPath": "data/receipt-photos"`, `"Endpoint": ""`, `"Bucket": ""`, `"Region": "auto"`, `"ForcePathStyle": true` with clear comment explaining that `R2_ACCESS_KEY_ID` and `R2_SECRET_ACCESS_KEY` come only from environment variables.
- In `docker-compose.yml`:
  - Under `services.api.environment`, add:
    - `PhotoStorage__Provider: ${PhotoStorage__Provider:-Local}`
    - `PhotoStorage__Endpoint: ${PhotoStorage__Endpoint:-}`
    - `PhotoStorage__Bucket: ${PhotoStorage__Bucket:-}`
    - `R2_ACCESS_KEY_ID: ${R2_ACCESS_KEY_ID:-}`
    - `R2_SECRET_ACCESS_KEY: ${R2_SECRET_ACCESS_KEY:-}`
  - Under `services.api`, mount `volumes: - photo_data:/app/data/receipt-photos`.
  - Under top-level `volumes:`, declare `photo_data:`.
- Verify `docker compose config --quiet` exits `0`, unset `PhotoStorage__Provider` renders `Local`, and `PhotoStorage__Provider=R2` renders `R2`.

- [ ] **Step 2: Run full unit tests, full integration tests, and Blazor `--no-incremental` build to get exact final counts**

Run:
- `dotnet test tests/BillsMinimalApi.UnitTests`
- `dotnet test tests/BillsMinimalApi.Tests`
- `dotnet build bills-frontend/BillsFrontEndBlazor --no-incremental`
Expected: ALL tests PASS (record exact unit, integration, and combined totals!), 0 C# compiler warnings, 0 errors.

- [ ] **Step 3: Update `README.md` and `BillsMinimalApi/README.md`**

Document:
- Receipt photo object storage (`PhotoStorage:Provider = "Local"` default with Docker volume `photo_data`; Cloudflare R2 / S3-compatible bucket via `PhotoStorage__Provider=R2`, `PhotoStorage__Endpoint`, `PhotoStorage__Bucket`, `R2_ACCESS_KEY_ID`, `R2_SECRET_ACCESS_KEY`).
- Upload normalization (`<= 1600px` upright JPEG q=80), opaque immutable `StorageKey` + `SizeBytes`, `X-Content-Type-Options: nosniff`, and Postgres `AFTER DELETE` trigger → `PendingPhotoDeletions` durable outbox worker.
- Update every mention of receipt photo storage (`bytea` in Postgres → object storage) and exact verified unit + integration + total test counts in both READMEs.

- [ ] **Step 4: Re-verify git status and commit**

Run `git status --short` (confirm only Task 4 files + untouched `docs/mobile-layout-follow-up.md` and `overview.png`), then commit:
```bash
git add BillsMinimalApi/appsettings.json docker-compose.yml README.md BillsMinimalApi/README.md
git commit -m "Configure PhotoStorage settings, Docker photo volume and R2 env vars, and update documentation" -- BillsMinimalApi/appsettings.json docker-compose.yml README.md BillsMinimalApi/README.md
```
