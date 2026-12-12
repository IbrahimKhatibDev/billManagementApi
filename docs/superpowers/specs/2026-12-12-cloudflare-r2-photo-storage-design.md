# Cloudflare R2 / S3-Compatible Receipt Photo Storage (Project 7)

**Date:** 2026-12-12
**Status:** Draft — awaiting owner approval
**Branch (planned):** `r2-photo-storage` (off `main`)

## 1. Intent & Why

Currently `ReceiptPhoto.Bytes` stores raw uploaded receipt images (`bytea`, up to 4 × 5 MB per expense) directly inside PostgreSQL. As the app moves toward hosted/multi-user and subscription use, keeping image blobs in Postgres inflates managed database storage cost (10–20× object storage) and bloats every `pg_dump`, snapshot, and restore.

Moving stored receipt photos out of Postgres onto **Cloudflare R2** (via the standard S3 API) keeps Postgres lean while taking advantage of R2's `$0` egress fees, 10 GB/month free tier, and S3 portability (no vendor lock-in). Because the app is pre-launch with no live production photo data to migrate, this is a clean cutover that drops `ReceiptPhotos.Bytes` in favor of opaque object keys, keeps a zero-config local filesystem store for local development and integration tests, normalizes stored uploads with Project 6's `ReceiptImageNormalizer`, and guarantees zero orphaned objects across all delete paths via a Postgres-triggered durable deletion outbox.

## 2. Goals, Non-Goals & Anti-Goals

**Goals:**
- Introduce an `IReceiptPhotoStore` storage seam with two implementations:
  - `S3ReceiptPhotoStore` (`AWSSDK.S3`) configured for Cloudflare R2 (and any S3-compatible endpoint).
  - `LocalFileReceiptPhotoStore` as the zero-config default for local development, `docker compose up`, and integration tests.
- Replace `ReceiptPhotos.Bytes` (`bytea`) with an opaque, immutable `StorageKey` (`receipt-photos/{guid:N}`) and `SizeBytes` (`bigint`).
- Normalize stored receipt photos on upload with `ReceiptImageNormalizer` (`<= 1600px` upright JPEG q=80 for real images; small upright JPEGs and non-image test stubs pass through untouched).
- Keep serving photos privately through `GET /restapi/receipt-photos/{id}` (streamed, never buffered in full in API memory) → Blazor `/receipt-photo/{id}`, adding `X-Content-Type-Options: nosniff` on both routes.
- Guarantee zero orphaned objects across all delete paths (single photo delete, expense delete cascade, last-member space delete cascade, and failed upload rollbacks) using a Postgres `AFTER DELETE` trigger → `PendingPhotoDeletions` outbox table + `BackgroundService` worker with `FOR UPDATE SKIP LOCKED` lease claiming and exponential backoff.
- Keep `BillsMinimalApi.Contracts` 100% dependency-free and all existing `/restapi/expenses/{id}/photos` and `/restapi/receipt-photos/{id}` HTTP contracts and Blazor UI behavior unchanged.

**Non-Goals:**
- Migrating existing `bytea` photo rows into R2 (confirmed pre-launch clean cutover).
- Public R2 buckets or presigned browser redirect URLs.
- Per-user photo storage quotas or subscription gating (Project 8; adding `SizeBytes` now makes quotas a single `SUM("SizeBytes")` query later).
- Running a local MinIO/Garage container in `docker-compose.yml` or Testcontainers.

**Anti-Goals:**
- Embedding `SpaceId`, `ExpenseId`, `UserId`, or user-supplied filenames in `StorageKey` (moving an expense between spaces must remain a pure Postgres `SpaceId` update with zero R2 copy/delete calls, and keys must never leak user metadata).
- Reading `R2_ACCESS_KEY_ID` or `R2_SECRET_ACCESS_KEY` from `IConfiguration` or `appsettings.json`, or logging credentials, bucket URLs, or exception messages that echo secrets.
- Holding a PostgreSQL transaction open while making network HTTP calls to Cloudflare R2.
- Allowing `LocalFileReceiptPhotoStore` to read or write outside its configured root directory (path traversal).
- Returning HTTP `500` when a stored object is missing in the bucket/disk (`404`) or when object storage is temporarily unreachable (`503`).

## 3. Constraints

- **Stack:** .NET 10 / ASP.NET Core Minimal API, EF Core + Npgsql (PostgreSQL 16), `AWSSDK.S3` (Apache 2.0), existing `SkiaSharp` (`ReceiptImageNormalizer`), xUnit.
- **Contracts purity:** `BillsMinimalApi.Contracts` stays 100% dependency-free.
- **Secrets strictly from environment:** `R2_ACCESS_KEY_ID` and `R2_SECRET_ACCESS_KEY` are read strictly from `Environment.GetEnvironmentVariable(...)` (via an injectable delegate for unit tests, matching `ReceiptSetup`), never `IConfiguration`.
- **Cloudflare R2 S3 SDK compatibility:** `AWSSDK.S3` v3.7+/v4 defaults to streaming SigV4 payload signing and flexible checksum headers/trailers that R2 rejects with `NotImplemented` / `SignatureDoesNotMatch`. `S3ReceiptPhotoStore` MUST configure `ForcePathStyle` (default `true`), `AuthenticationRegion = "auto"`, `RequestChecksumCalculation = WHEN_REQUIRED`, `ResponseChecksumValidation = WHEN_REQUIRED`, and per-request `DisablePayloadSigning = true` + `DisableDefaultChecksumValidation = true` on `PutObjectRequest`.
- **Test & dev isolation:** `PostgresApiFixture` must force `PhotoStorage:Provider = "Local"` pointing at a unique per-run temp directory (wiped in `ResetAsync`, deleted in `DisposeAsync`) so integration tests never touch real R2 even on a machine with `R2_ACCESS_KEY_ID` set.
- **Zero visual/UX changes:** Blazor UI (`ExpenseForm.razor`, `ReceiptScanSheet.razor`) stays unchanged; Blazor's `/receipt-photo/{id}` proxy only adds `X-Content-Type-Options: nosniff`.

## 4. Approaches Considered

| Approach | Summary | Trade-offs |
| :--- | :--- | :--- |
| **A. `IReceiptPhotoStore` (`AWSSDK.S3` for R2 + local disk default), API-streamed reads, Postgres-triggered durable delete outbox *(Chosen by owner)*** | Private R2 bucket in prod via env vars; zero-config local filesystem store in dev/tests; stream reads through existing API/Blazor routes; `AFTER DELETE` trigger populates `PendingPhotoDeletions` drained by a `BackgroundService`. | Adds `AWSSDK.S3`, one outbox table, and a background worker; photo bytes stream through API/Blazor (free on R2's `$0` egress). Keeps bucket private, zero Blazor UX changes, fast local dev/tests, and zero orphan leaks. |
| **B. Presigned R2 redirect URLs** | `GET /restapi/receipt-photos/{id}` returns a short-lived presigned R2 GET URL; Blazor redirects the browser straight to R2. | Saves API/Blazor bandwidth at high scale, but requires a browser-reachable public R2/MinIO host (awkward in local dev and Tailscale private hosting), requires Blazor proxy changes, and deleted photos remain reachable until URL expiry. |
| **C. S3-only with MinIO/Garage in Docker Compose + best-effort deletes** | Single `S3ReceiptPhotoStore` running against a local MinIO container in dev/tests; deletes call `DeleteObjectAsync` best-effort after commit. | Exercises real S3 locally, but adds a heavy container to Docker Compose and Testcontainers and leaks orphaned R2 files whenever a delete hits a transient network error or process crash. |

## 5. Design

### 5.1 Storage Seam & Configuration (`PhotoStorageOptions`, `IReceiptPhotoStore`, `PhotoStorageSetup`)

Files live under `BillsMinimalApi/Photos/`:

```csharp
public interface IReceiptPhotoStore
{
    Task PutAsync(string storageKey, ReadOnlyMemory<byte> bytes, string contentType, CancellationToken cancellationToken);
    Task<Stream?> OpenReadAsync(string storageKey, CancellationToken cancellationToken);
    Task DeleteAsync(string storageKey, CancellationToken cancellationToken);
}
```

- **`PhotoStorageOptions`** (`SectionName = "PhotoStorage"`):
  - `public const string AccessKeyVariable = "R2_ACCESS_KEY_ID";`
  - `public const string SecretKeyVariable = "R2_SECRET_ACCESS_KEY";`
  - `Provider`: `"Local"` (default) or `"R2"` (case-insensitive; `"S3"` accepted as an alias for `"R2"`). Any blank or unknown value fails fast at startup with `InvalidOperationException`.
  - `LocalPath`: `"data/receipt-photos"` (default for `"Local"`; relative paths resolved against `IHostEnvironment.ContentRootPath`).
  - `Endpoint`: `""` (required for `"R2"`/`"S3"`; must be a valid absolute `https://` URI, or `http://` only when `IHostEnvironment.IsDevelopment()` is true — e.g. `https://<account-id>.r2.cloudflarestorage.com`).
  - `Bucket`: `""` (required non-empty for `"R2"`/`"S3"`).
  - `Region`: `"auto"` (default for Cloudflare R2; overrideable for AWS S3/B2/Spaces).
  - `ForcePathStyle`: `true` (default; compatible with R2 and S3-compatible endpoints).
- **`PhotoStorageSetup.AddPhotoStorage(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)`** (plus `internal` overload accepting `Func<string, string?> getEnvironmentVariable` for deterministic unit tests):
  - Validates `Provider`.
  - When `"Local"`: validates `LocalPath` is non-empty, resolves relative paths against `environment.ContentRootPath`, registers `LocalFileReceiptPhotoStore` as singleton `IReceiptPhotoStore`.
  - When `"R2"` / `"S3"`: validates `Bucket`, `Endpoint` (scheme rules above), and reads `R2_ACCESS_KEY_ID` + `R2_SECRET_ACCESS_KEY` strictly via `getEnvironmentVariable` (never `IConfiguration`). If any is missing or whitespace, throws `InvalidOperationException` at startup (fail-fast — misconfigured object storage in production must never boot silently). Registers singleton `IAmazonS3` and singleton `S3ReceiptPhotoStore` as `IReceiptPhotoStore`.
  - Registers `PhotoDeletionSignal` (singleton) and `PhotoDeletionWorker` (`AddHostedService<PhotoDeletionWorker>()`).
- **`LocalFileReceiptPhotoStore`**:
  - Stores each key (`receipt-photos/{guid:N}`) under `{rootDir}/{storageKey}` (creating subdirectories as needed).
  - Strictly validates `storageKey` (non-empty, safe relative path, `Path.GetFullPath` inside `rootDir` with trailing directory separator check; throws `ArgumentException` on traversal attempts).
  - `PutAsync`: writes to a sibling temp file (`{target}.{guid:N}.tmp`) and atomically replaces via `File.Move(tmp, target, overwrite: true)`, cleaning up the temp file on failure.
  - `OpenReadAsync`: returns a read-only async `FileStream` (`FileShare.Read`), or `null` on `FileNotFoundException` / `DirectoryNotFoundException`.
  - `DeleteAsync`: deletes target file if it exists; treats missing file/directory as success (idempotent).
- **`S3ReceiptPhotoStore`**:
  - Configured with `AmazonS3Config { ServiceURL = endpoint, AuthenticationRegion = region, ForcePathStyle = forcePathStyle, RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED, ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED, Timeout = TimeSpan.FromSeconds(30) }` and `BasicAWSCredentials(accessKey.Trim(), secretKey.Trim())`.
  - `PutAsync`: builds `PutObjectRequest` with `BucketName`, `Key = storageKey`, `InputStream` over `bytes`, `ContentType`, `DisablePayloadSigning = true`, `DisableDefaultChecksumValidation = true`.
  - `OpenReadAsync`: calls `GetObjectAsync(bucket, storageKey, ct)` and returns a `Stream` wrapper whose `Dispose`/`DisposeAsync` disposes both the response stream and the underlying `GetObjectResponse`. Catches `AmazonS3Exception` with `StatusCode == HttpStatusCode.NotFound` or `ErrorCode is "NoSuchKey" or "NotFound"` and returns `null`.
  - `DeleteAsync`: calls `DeleteObjectAsync(bucket, storageKey, ct)`; treats 404/`NoSuchKey` as success (idempotent).

### 5.2 Database Schema & Migration

New EF Core migration `MoveReceiptPhotosToObjectStorage`:
- **`ReceiptPhotos` table (`ReceiptPhoto` model):**
  - Pre-launch cutover SQL: `DELETE FROM "ReceiptPhotos";` (safe because no live production photos exist yet).
  - Drop column `"Bytes"` (`bytea`).
  - Add column `"StorageKey"` (`character varying(200)` / `text`, `NOT NULL`), with unique index `IX_ReceiptPhotos_StorageKey`.
  - Add column `"SizeBytes"` (`bigint`, `NOT NULL`), with check constraint `CK_ReceiptPhotos_SizeBytes` (`"SizeBytes" > 0`).
  - Existing columns (`Id`, `ExpenseId`, `SpaceId`, `Position`, `ContentType`, `CreateTime`), unique index `(ExpenseId, Position)`, `CK_ReceiptPhotos_Position`, space query filter, and `ON DELETE CASCADE` foreign keys to `Expenses` and `Spaces` stay intact.
- **`PendingPhotoDeletions` table (`PendingPhotoDeletion` model — not space-scoped, internal operational outbox):**
  - `Id` (`bigint` identity PK)
  - `StorageKey` (`character varying(200)`, `NOT NULL`)
  - `EnqueuedAt` (`timestamp with time zone`, `NOT NULL`)
  - `NextAttemptAt` (`timestamp with time zone`, `NOT NULL`)
  - `Attempts` (`integer`, `NOT NULL`, default `0`)
  - Index `IX_PendingPhotoDeletions_NextAttemptAt` on `("NextAttemptAt", "Id")` for fast worker polling.
- **Postgres trigger (in migration `Up` and dropped in `Down`):**
  ```sql
  CREATE OR REPLACE FUNCTION enqueue_receipt_photo_deletion()
  RETURNS TRIGGER AS $$
  BEGIN
      INSERT INTO "PendingPhotoDeletions" ("StorageKey", "EnqueuedAt", "NextAttemptAt", "Attempts")
      VALUES (OLD."StorageKey", NOW() AT TIME ZONE 'UTC', NOW() AT TIME ZONE 'UTC', 0);
      RETURN OLD;
  END;
  $$ LANGUAGE plpgsql;

  CREATE TRIGGER trg_receipt_photos_enqueue_deletion
  AFTER DELETE ON "ReceiptPhotos"
  FOR EACH ROW
  EXECUTE FUNCTION enqueue_receipt_photo_deletion();
  ```
  - Guarantees every deleted `ReceiptPhoto` row — whether via `DELETE /restapi/receipt-photos/{id}`, `DELETE /restapi/expenses/{id}` (`ON DELETE CASCADE`), `POST /restapi/spaces/{id}/leave` last-member space delete (`ON DELETE CASCADE`), or any future cascade — atomically enqueues its `StorageKey` inside the same Postgres transaction, and rolls back automatically if the transaction rolls back.

### 5.3 Upload, Read, Move & Delete Flows

- **Upload (`POST /restapi/expenses/{id}/photos`):**
  1. Validate files (`ImageUploadRules.Check`), verify expense exists in current space & `BillId is null`, verify free positions (`taken.Count + photos.Count <= MaxPhotos`).
  2. Read and normalize each photo via `ReceiptImageNormalizer.Normalize(new ReceiptImage(contentType, rawBytes))` (real images become upright `<= 1600px` JPEG q=80; small upright JPEGs and non-image test stubs pass through untouched).
  3. Generate opaque key `$"receipt-photos/{Guid.NewGuid():N}"` for each photo and upload sequentially to `IReceiptPhotoStore.PutAsync(...)`.
     - If caller cancels (`cancellationToken.IsCancellationRequested`), clean up any already-uploaded keys best-effort (with `CancellationToken.None` + short timeout) and propagate `OperationCanceledException`.
     - If storage throws a non-cancellation error mid-batch: best-effort delete any keys already uploaded in this request, log warning (exception type only), and return `503 Service Unavailable` (`ProblemDetails`: `"Photo storage is temporarily unavailable — try again."`).
  4. Add `ReceiptPhoto` rows (`ExpenseId`, `Position`, `ContentType = normalized.ContentType`, `StorageKey`, `SizeBytes = normalized.Bytes.Length`) and `SaveChangesAsync`.
  5. If `SaveChangesAsync` fails (e.g., `UniqueViolation` / `ForeignKeyViolation` race or unexpected DB error): clean up every key uploaded in this request (best-effort `store.DeleteAsync`; if a key's delete fails, attempt a best-effort enqueue into `PendingPhotoDeletions` so the background worker retries it), then return the existing `409 Conflict` for `UniqueViolation`/`ForeignKeyViolation` or rethrow.
- **Read (`GET /restapi/receipt-photos/{id}` & Blazor `/receipt-photo/{id}`):**
  - Query `{ p.ContentType, p.StorageKey }` (space query filter applies). Missing row → `404`.
  - Call `store.OpenReadAsync(photo.StorageKey, cancellationToken)`:
    - `null` (missing object) → log warning with `PhotoId` only, return `404 Not Found`.
    - Non-cancellation storage exception → log warning with `PhotoId` and exception type only, return `503 Service Unavailable`.
  - Set `Cache-Control: private, no-cache` and `X-Content-Type-Options: nosniff`, and return `Results.Stream(stream, photo.ContentType)` (ASP.NET Core disposes the returned stream after streaming completes).
  - In `bills-frontend/BillsFrontEndBlazor/Program.cs`, `/receipt-photo/{id}` also sets `X-Content-Type-Options: nosniff` on the proxied response.
- **Move expense between spaces (`PUT /restapi/expenses/{id}`):**
  - Completely unchanged (`ExecuteUpdateAsync` updates `ReceiptPhotos.SpaceId` only; `StorageKey` is opaque and immutable, so zero R2 calls occur).
- **Delete & Outbox Worker (`PhotoDeletionSignal`, `PhotoDeletionWorker`):**
  - `ReceiptPhotoEndpoints` `DELETE`, `ExpenseEndpoints` `DELETE`, and `SpaceEndpoints` `POST /leave` (when `DeletedSpace == true`) call `deletionSignal.Notify()` after DB commit so the worker wakes immediately instead of waiting for its poll interval.
  - `PhotoDeletionWorker : BackgroundService` wakes on `PhotoDeletionSignal` or a 30-second fallback poll timer, and loops draining batches of up to 20 due rows while work remains:
    1. **Short claim step (no R2 call inside DB transaction):** runs one atomic SQL `UPDATE ... WHERE "Id" IN (SELECT "Id" FROM "PendingPhotoDeletions" WHERE "NextAttemptAt" <= @now ORDER BY "NextAttemptAt", "Id" LIMIT 20 FOR UPDATE SKIP LOCKED) RETURNING "Id", "StorageKey", "Attempts"` setting `"Attempts" = "Attempts" + 1` and `"NextAttemptAt" = @now + 5 minutes` (lease).
    2. **External delete outside any transaction:** for each claimed row, calls `store.DeleteAsync(item.StorageKey, stoppingToken)`:
       - On success: deletes row by `Id` from `"PendingPhotoDeletions"`.
       - On non-cancellation failure: computes backoff `min(30s * 2^(attempts - 1), 1 hour)`, updates `NextAttemptAt`, and logs a warning with `StorageKey`, `Attempts`, and exception type (never credentials or endpoints).
  - Expose a testable `DrainOnceAsync(CancellationToken ct)` method on a scoped/injectable `PhotoDeletionProcessor` (called by `PhotoDeletionWorker`) so both unit and integration tests can drain deterministically without flaky `Task.Delay` loops!

### 5.4 Docker, Settings & Documentation

- `BillsMinimalApi/appsettings.json`: add `"PhotoStorage"` section documenting `"Provider": "Local"`, `"LocalPath": "data/receipt-photos"`, `"Endpoint": ""`, `"Bucket": ""`, `"Region": "auto"`, `"ForcePathStyle": true` (and explicitly noting credentials come only from `R2_ACCESS_KEY_ID` / `R2_SECRET_ACCESS_KEY`).
- `docker-compose.yml`:
  - Mount named volume `photo_data:/app/data/receipt-photos` on `api` (and declare `photo_data:` under top-level `volumes:`).
  - Pass `PhotoStorage__Provider: ${PhotoStorage__Provider:-Local}`, `PhotoStorage__Endpoint: ${PhotoStorage__Endpoint:-}`, `PhotoStorage__Bucket: ${PhotoStorage__Bucket:-}`, `R2_ACCESS_KEY_ID: ${R2_ACCESS_KEY_ID:-}`, `R2_SECRET_ACCESS_KEY: ${R2_SECRET_ACCESS_KEY:-}` into `api.environment` (using `:-Local` for `Provider` so an unset shell variable never passes `""` and trips startup validation).
- `README.md` & `BillsMinimalApi/README.md`: document Cloudflare R2 / S3-compatible photo storage setup, local filesystem default, env vars, durable deletion outbox, and updated test counts.

## 6. What's Left to the Builder

- Exact `AWSSDK.S3` NuGet version (latest stable supporting .NET 10, `RequestChecksumCalculation`, `DisablePayloadSigning`, `DisableDefaultChecksumValidation`).
- Exact helper decomposition inside `BillsMinimalApi/Photos/` (e.g. `S3ObjectStream` wrapper class, `PhotoDeletionProcessor` + `PhotoDeletionWorker` split, `PhotoStorageKeys.NewKey()`).
- Exact `PostgresApiFixture` test isolation mechanics (e.g. overriding `PhotoStorage__Provider=Local` and `PhotoStorage__LocalPath` to a unique temp directory before factory startup, clearing `PendingPhotoDeletions` and temp directory files in `ResetAsync`, deleting temp directory in `DisposeAsync`).

## 7. Verification Plan

- **Unit tests (`tests/BillsMinimalApi.UnitTests/`):**
  - `LocalFileReceiptPhotoStoreTests`: round-trip put/read/delete, atomic overwrite, missing key returns `null` on read and succeeds on delete, path-traversal keys (`../escape`, `/abs`, `a\b`) rejected with `ArgumentException`.
  - `S3ReceiptPhotoStoreTests` (mocking `IAmazonS3`): verifies `PutObjectRequest` sets `BucketName`, `Key`, `ContentType`, `DisablePayloadSigning = true`, `DisableDefaultChecksumValidation = true`; `OpenReadAsync` streams bytes, disposes `GetObjectResponse` when stream is disposed, and maps `AmazonS3Exception(NotFound / NoSuchKey)` to `null`; `DeleteAsync` treats `NotFound` as success.
  - `PhotoStorageSetupTests`: defaults to `LocalFileReceiptPhotoStore`; wires `S3ReceiptPhotoStore` when `Provider=R2` (or `S3`) + `Endpoint` + `Bucket` + env credentials; ignores credentials placed in `IConfiguration`; fails fast with `InvalidOperationException` on unknown/blank provider, missing bucket/endpoint, non-HTTPS endpoint outside Development, or missing `R2_ACCESS_KEY_ID` / `R2_SECRET_ACCESS_KEY`.
  - `PhotoDeletionProcessorTests`: verifies backoff math (`30s`, `60s`, `120s`, capped at `1h`).
- **Integration tests (`tests/BillsMinimalApi.Tests/`):**
  - All existing `ReceiptPhotoTests` and `ExpensePhotoIdsTests` pass unchanged (now backed by `LocalFileReceiptPhotoStore` + `StorageKey` + `SizeBytes`), plus:
    - Real oversized PNG / EXIF-rotated JPEG uploaded to `POST /restapi/expenses/{id}/photos` is stored normalized (`<= 1600px`, upright `image/jpeg`, `SizeBytes` matches stored object).
    - `GET /restapi/receipt-photos/{id}` returns `X-Content-Type-Options: nosniff` and `Cache-Control: private, no-cache`, and returns `404` if the backing object is missing on disk.
    - Storage failure during upload rolls back already-uploaded objects in the batch and writes zero DB rows (`503`); storage failure during read returns `503` without leaking internal details.
    - All 3 delete paths (single photo delete, expense delete, last-member space delete) populate `PendingPhotoDeletions` via the Postgres trigger, and draining via `PhotoDeletionProcessor` removes the backing file and clears the outbox row.
    - Moving an expense between spaces keeps its photo readable with the exact same `StorageKey` and zero `PendingPhotoDeletions` rows.
    - Failed `DeleteAsync` during drain increments `Attempts`, pushes `NextAttemptAt` forward, and succeeds on the next retry once storage recovers.
- **Full regression:** `dotnet test tests/BillsMinimalApi.UnitTests`, `dotnet test tests/BillsMinimalApi.Tests`, `dotnet build bills-frontend/BillsFrontEndBlazor --no-incremental` (0 warnings).
- **Optional live smoke test:** With a real Cloudflare R2 bucket + `R2_ACCESS_KEY_ID` / `R2_SECRET_ACCESS_KEY`, run one upload → view → move → delete cycle via `docker compose up --build` to verify R2 wire compatibility end-to-end.
