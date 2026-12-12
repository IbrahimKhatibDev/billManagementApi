# Two-Tier Gemini Receipt Scanner & Image Optimization Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Switch the default receipt scanner to a low-cost two-tier Gemini REST reader (`gemini-2.5-flash-lite` → `gemini-2.5-flash` fallback) with thinking disabled, `systemInstruction` implicit prefix caching, and `SkiaSharp` server-side image normalization, while keeping `ClaudeReceiptReader` switchable via configuration.

**Architecture:** Reuses the existing `IReceiptReader` seam and `RawReceiptReading` / `ReceiptRequest.Instructions` / `ReceiptRequest.Parse` pipeline. Adds a pure MIT `SkiaSharp` image normalizer, a dependency-free typed `HttpClient` Gemini REST client (`x-goog-api-key` header, never in URLs), and a `TwoTierReceiptReader` that escalates only on genuine failure or weak-read signals (never on taxed Canadian receipts where `sum(items) < total` or explicit non-receipt photos).

**Tech Stack:** .NET 10 / ASP.NET Core Minimal API, `SkiaSharp` + `SkiaSharp.NativeAssets.Linux.NoDependencies` (MIT), Gemini `v1beta` REST API (`HttpClient`), xUnit.

**Spec:** [docs/superpowers/specs/2026-12-11-gemini-receipt-scanner-design.md](../specs/2026-12-11-gemini-receipt-scanner-design.md)

## Global Constraints

- `BillsMinimalApi.Contracts` stays 100% dependency-free (no changes needed to `Contracts` in this plan).
- API keys (`GEMINI_API_KEY`, `ANTHROPIC_API_KEY`) are read ONLY from `Environment.GetEnvironmentVariable(...)`, never `IConfiguration` or `appsettings.json`, never placed in URL query strings (`?key=...`), and never logged.
- Privacy & logs: never log receipt text, merchant names, items, notes, amounts, response bodies, or API keys — only counts, model names, token counts, duration, and booleans.
- Image normalization uses `SkiaSharp` + `SkiaSharp.NativeAssets.Linux.NoDependencies` (MIT) — never `SixLabors.ImageSharp`.
- Existing `/restapi/receipts/read` HTTP contract, `ReceiptReadings.FromRaw`, Blazor UI, and stored expense photo originals (`POST /restapi/expenses/{id}/photos`) remain unchanged.
- Corrupt image bytes and upstream HTTP/JSON/timeout errors must return `ReceiptReaderResult.Failed(...)` (never HTTP `500`), while caller cancellation (`cancellationToken.IsCancellationRequested`) must propagate `OperationCanceledException` immediately.
- Git discipline: branch `gemini-receipt-scanner` off `main`; plain single-sentence commit messages (no `feat:` prefix); explicit `git add <paths>` and `git commit -m "..." -- <paths>`; never stage or touch `docs/mobile-layout-follow-up.md` or `overview.png`.
- Verification commands (repo root):
  - `dotnet test tests/BillsMinimalApi.UnitTests`
  - `dotnet test tests/BillsMinimalApi.Tests` (Docker required)
  - `dotnet build bills-frontend/BillsFrontEndBlazor --no-incremental` (0 warnings)

## Review Focus

1. **EXIF-rotated oversized image vs. corrupt bytes** — a 90°-rotated 2400×1800 photo must come out upright with longest edge `<= 1600px` JPEG, while corrupt/stub bytes (`[1, 2, 3]`) pass through untouched without throwing — pinned in Task 1 (`Oversized_and_exif_rotated_images_normalize_and_corrupt_bytes_pass_through`).
2. **Gemini `promptFeedback.blockReason` (empty `candidates`) & safety `finishReason`** — a blocked prompt response with no `candidates` array must return `DeclinedMessage` cleanly without throwing `KeyNotFoundException` — pinned in Task 2 (`Safety_and_prompt_block_responses_return_declined_and_malformed_json_never_throws`).
3. **Caller cancellation mid-Tier-1 flight** — if the HTTP caller disconnects while Flash-Lite is in flight, `OperationCanceledException` must propagate immediately and NEVER trigger a paid Tier 2 Flash call — pinned in Task 3 (`Caller_cancellation_during_tier_one_propagates_without_calling_tier_two`).
4. **Canadian taxed receipts (`sum(items) < total`) and explicit non-receipt photos** — GST/HST/PST/QST receipts where `sum(items) < total` and non-receipts (`merchant == null, total == null, items == [], note != null`) must stay on Tier 1 and NOT escalate — pinned in Task 3 (`Taxed_canadian_receipt_and_non_receipt_stay_on_tier_one`).
5. **Key in `IConfiguration` ignored & invalid `Receipts:Provider` fails fast** — putting `GEMINI_API_KEY` in `IConfiguration` must NOT activate Gemini (falls back to `UnconfiguredReceiptReader`), and a typo in `Receipts:Provider` throws `InvalidOperationException` at startup — pinned in Task 4 (`AddReceiptReading_wires_gemini_claude_unconfigured_and_rejects_unknown_provider`).

## File Structure

- **Create:**
  - `BillsMinimalApi/Receipts/ReceiptImageNormalizer.cs` — `SkiaSharp` EXIF auto-orient, proportional downscale (`<= 1600px`), JPEG q=80 re-encode with small-JPEG and corrupt-byte passthrough
  - `BillsMinimalApi/Receipts/GeminiReceiptRequest.cs` — Gemini `v1beta` REST payload builder (`systemInstruction`, `thinkingBudget: 0`, `responseJsonSchema`) and response parser
  - `BillsMinimalApi/Receipts/GeminiReceiptReader.cs` — single-model Gemini `IReceiptReader` using typed `HttpClient` + `x-goog-api-key` header
  - `BillsMinimalApi/Receipts/ReceiptReadQuality.cs` — pure `ShouldEscalate(ReceiptReaderResult)` heuristic
  - `BillsMinimalApi/Receipts/TwoTierReceiptReader.cs` — orchestrates normalization + Tier 1 → optional Tier 2 escalation within shared deadline
  - Tests: `ReceiptImageNormalizerTests.cs`, `GeminiReceiptRequestTests.cs`, `GeminiReceiptReaderTests.cs`, `TwoTierReceiptReaderTests.cs`, `ReceiptSetupTests.cs` (all in `tests/BillsMinimalApi.UnitTests/`)
- **Modify:**
  - `BillsMinimalApi/BillsMinimalApi.csproj` — add `SkiaSharp` and `SkiaSharp.NativeAssets.Linux.NoDependencies`
  - `BillsMinimalApi/Receipts/IReceiptReader.cs` — add optional `long? CachedInputTokens = null, bool Escalated = false` to `ReceiptReaderResult`
  - `BillsMinimalApi/Receipts/ReceiptOptions.cs` — add `Provider`, `GeminiModel`, `GeminiFallbackModel`, `GeminiApiKeyVariable`
  - `BillsMinimalApi/Receipts/ReceiptSetup.cs` — wire Gemini (default), Claude (switchable), or `UnconfiguredReceiptReader`
  - `BillsMinimalApi/Endpoints/ReceiptEndpoints.cs` — log `{CachedInputTokens}` and `{Escalated}` (numbers/booleans only)
  - `BillsMinimalApi/appsettings.json` — add `Provider`, `GeminiModel`, `GeminiFallbackModel` under `Receipts`
  - `docker-compose.yml` — pass `GEMINI_API_KEY: ${GEMINI_API_KEY:-}` alongside `ANTHROPIC_API_KEY`
  - `README.md`, `BillsMinimalApi/README.md` — document two-tier Gemini default, env vars, normalization, and final test counts

---

### Task 1: Server-Side Image Normalizer (`SkiaSharp`) & `ReceiptReaderResult` Telemetry Fields

**Files:**
- Modify: `BillsMinimalApi/BillsMinimalApi.csproj`
- Modify: `BillsMinimalApi/Receipts/IReceiptReader.cs`
- Create: `BillsMinimalApi/Receipts/ReceiptImageNormalizer.cs`
- Test: `tests/BillsMinimalApi.UnitTests/ReceiptImageNormalizerTests.cs`

**Interfaces:**
- Consumes: existing `ReceiptImage`, `ReceiptReaderResult` (`IReceiptReader.cs`)
- Produces:
  - `ReceiptReaderResult(RawReceiptReading? Reading, string? FailureReason, string? Model = null, long? InputTokens = null, long? OutputTokens = null, long? CachedInputTokens = null, bool Escalated = false)` (preserving existing 1–5 arg calls to `Read(...)` and `Failed(...)`)
  - `ReceiptImageNormalizer`:
    - `public const int MaxEdge = 1600;`
    - `public const int JpegQuality = 80;`
    - `public const int PassThroughMaxBytes = 250 * 1024;`
    - `public static ReceiptImage Normalize(ReceiptImage image)`
    - `public static IReadOnlyList<ReceiptImage> NormalizeAll(IReadOnlyList<ReceiptImage> images)`

- [ ] **Step 1: Add `SkiaSharp` and `SkiaSharp.NativeAssets.Linux.NoDependencies` to `BillsMinimalApi/BillsMinimalApi.csproj`**

Add latest stable `SkiaSharp` and `SkiaSharp.NativeAssets.Linux.NoDependencies` packages (verify `dotnet restore` succeeds cleanly with 0 warnings on Apple Silicon macOS).

- [ ] **Step 2: Write failing unit tests in `tests/BillsMinimalApi.UnitTests/ReceiptImageNormalizerTests.cs`**

Cover:
- `Oversized_and_exif_rotated_images_normalize_and_corrupt_bytes_pass_through` *(Review Focus #1 — generates real in-memory bitmaps via `SKBitmap`: (a) 2400×1800 PNG → normalized to `image/jpeg` with dimensions `1600×1200`; (b) 800×600 JPEG with EXIF Orientation tag `6` (`RightTop`, 90° CW) → normalized to upright `600×800` `image/jpeg` with top-left pixel matching expected rotated corner; (c) corrupt `[1, 2, 3]` bytes → returned unchanged with same reference/bytes and no exception)*
- `Small_upright_jpeg_passes_through_without_reencoding` *(800×600 JPEG `<= 250 KB` returns the exact original byte array untouched)*
- `NormalizeAll_preserves_image_order` *(multiple images returned in the exact input order)*

- [ ] **Step 3: Run focused unit tests to verify RED**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter FullyQualifiedName~ReceiptImageNormalizerTests`
Expected: FAIL (`ReceiptImageNormalizer` does not exist).

- [ ] **Step 4: Extend `ReceiptReaderResult` in `IReceiptReader.cs` and implement `ReceiptImageNormalizer.cs`**

In `ReceiptImageNormalizer.Normalize`:
1. Open `SKCodec.Create(new SKMemoryStream(image.Bytes))`; if `null` or `Width <= 0 || Height <= 0`, return `image` unchanged.
2. If `image.ContentType == "image/jpeg" && codec.EncodedOrigin == SKEncodedOrigin.TopLeft && Math.Max(info.Width, info.Height) <= MaxEdge && image.Bytes.Length <= PassThroughMaxBytes`, return `image` unchanged.
3. Decode into `SKBitmap`, apply EXIF transform for `codec.EncodedOrigin` (handling all 8 `SKEncodedOrigin` values via `SKCanvas` matrix transform with swapped width/height for `LeftTop`, `RightTop`, `RightBottom`, `LeftBottom`), proportionally scale if `max(w, h) > MaxEdge` using `SKSamplingOptions(SKCubicResampler.Mitchell)`, encode to `SKEncodedImageFormat.Jpeg` quality `JpegQuality`.
4. If original was already upright `image/jpeg` with `max(w, h) <= MaxEdge` and encoded length `>= image.Bytes.Length`, keep `image`; otherwise return `new ReceiptImage("image/jpeg", encodedBytes)`. Dispose all `SKBitmap`/`SKImage`/`SKData`/`SKCodec` cleanly.

- [ ] **Step 5: Run unit tests & Blazor build to verify GREEN**

Run: `dotnet test tests/BillsMinimalApi.UnitTests` and `dotnet build bills-frontend/BillsFrontEndBlazor`
Expected: ALL unit tests PASS, 0 C# compiler warnings.

- [ ] **Step 6: Commit**

```bash
git add BillsMinimalApi/BillsMinimalApi.csproj BillsMinimalApi/Receipts/IReceiptReader.cs BillsMinimalApi/Receipts/ReceiptImageNormalizer.cs tests/BillsMinimalApi.UnitTests/ReceiptImageNormalizerTests.cs
git commit -m "Add SkiaSharp receipt image normalizer and cached/escalated telemetry fields on ReceiptReaderResult" -- BillsMinimalApi/BillsMinimalApi.csproj BillsMinimalApi/Receipts/IReceiptReader.cs BillsMinimalApi/Receipts/ReceiptImageNormalizer.cs tests/BillsMinimalApi.UnitTests/ReceiptImageNormalizerTests.cs
```

---

### Task 2: Gemini REST Request Builder, Schema & Response Parser (`GeminiReceiptRequest`)

**Files:**
- Create: `BillsMinimalApi/Receipts/GeminiReceiptRequest.cs`
- Test: `tests/BillsMinimalApi.UnitTests/GeminiReceiptRequestTests.cs`

**Interfaces:**
- Consumes: Task 1 (`ReceiptReaderResult` with `CachedInputTokens`), existing `ReceiptRequest.Instructions`, `ReceiptRequest.Parse`, `ClaudeReceiptReader.DeclinedMessage`, `ReceiptReadings.CouldNotRead`, `SpendingCategories.All`
- Produces:
  - `GeminiReceiptRequest`:
    - `public const int MaxOutputTokens = 8192;`
    - `public static string EndpointPath(string model)` → `$"v1beta/models/{Uri.EscapeDataString(model)}:generateContent"`
    - `public static string BuildJson(IReadOnlyList<ReceiptImage> images)`
    - `public static ReceiptReaderResult ParseResponse(string? responseJson, string requestedModel)`

- [ ] **Step 1: Write failing unit tests in `tests/BillsMinimalApi.UnitTests/GeminiReceiptRequestTests.cs`**

Cover:
- `BuildJson_puts_instructions_in_systemInstruction_images_in_order_thinking_off_and_json_schema`:
  - Verifies `systemInstruction.parts[0].text == ReceiptRequest.Instructions` (no `"Today's date"`).
  - Verifies `contents[0].role == "user"` has one `inlineData` (`mimeType`, base64 `data`) per image in order followed by a short user prompt text part.
  - Verifies `generationConfig.thinkingConfig.thinkingBudget == 0`, `responseMimeType == "application/json"`, `maxOutputTokens == 8192`, and `responseJsonSchema` includes all 7 required properties (`merchant`, `date`, `dateOrderClear`, `total`, `category` with all 13 `SpendingCategories.All` enum values, `items`, `note`).
- `ParseResponse_extracts_reading_modelVersion_and_token_usage_including_cached_tokens`:
  - Parses valid Gemini response with `modelVersion`, `usageMetadata` (`promptTokenCount`, `candidatesTokenCount`, `cachedContentTokenCount`), and text part JSON → returns `ReceiptReaderResult` with populated `Reading`, `Model`, `InputTokens`, `OutputTokens`, `CachedInputTokens`. Also confirms thought parts (`"thought": true`) are skipped if ever returned.
- `Safety_and_prompt_block_responses_return_declined_and_malformed_json_never_throws` *(Review Focus #2 — tests `promptFeedback.blockReason = "SAFETY"` with NO `candidates` property, `candidates[0].finishReason = "SAFETY"` / `"PROHIBITED_CONTENT"` / `"IMAGE_SAFETY"`, empty string, non-JSON string, and valid envelope whose candidate text is truncated invalid JSON → returns `DeclinedMessage` or `ReceiptReadings.CouldNotRead`, never throws)*.

- [ ] **Step 2: Run focused unit tests to verify RED**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter FullyQualifiedName~GeminiReceiptRequestTests`
Expected: FAIL (`GeminiReceiptRequest` does not exist).

- [ ] **Step 3: Implement `BillsMinimalApi/Receipts/GeminiReceiptRequest.cs`**

Build the JSON schema cleanly using `type: ["string", "null"]` / `type: ["number", "null"]` for nullable properties (standard JSON Schema 2020-12 supported directly by Gemini `responseJsonSchema`), `additionalProperties: false`, and all 7 fields in `required`. In `ParseResponse`, inspect `promptFeedback.blockReason` first, then `candidates[0].finishReason` (`SAFETY`, `RECITATION`, `PROHIBITED_CONTENT`, `BLOCKLIST`, `SPII`, `IMAGE_SAFETY`), then extract non-thought `text` parts and delegate to `ReceiptRequest.Parse(json)`.

- [ ] **Step 4: Run unit tests to verify GREEN**

Run: `dotnet test tests/BillsMinimalApi.UnitTests`
Expected: ALL unit tests PASS, 0 warnings.

- [ ] **Step 5: Commit**

```bash
git add BillsMinimalApi/Receipts/GeminiReceiptRequest.cs tests/BillsMinimalApi.UnitTests/GeminiReceiptRequestTests.cs
git commit -m "Add Gemini REST receipt request builder and response parser with thinking disabled and JSON schema" -- BillsMinimalApi/Receipts/GeminiReceiptRequest.cs tests/BillsMinimalApi.UnitTests/GeminiReceiptRequestTests.cs
```

---

### Task 3: `GeminiReceiptReader`, `ReceiptReadQuality` & `TwoTierReceiptReader`

**Files:**
- Create: `BillsMinimalApi/Receipts/GeminiReceiptReader.cs`
- Create: `BillsMinimalApi/Receipts/ReceiptReadQuality.cs`
- Create: `BillsMinimalApi/Receipts/TwoTierReceiptReader.cs`
- Test: `tests/BillsMinimalApi.UnitTests/GeminiReceiptReaderTests.cs`
- Test: `tests/BillsMinimalApi.UnitTests/TwoTierReceiptReaderTests.cs`

**Interfaces:**
- Consumes: Task 1 (`ReceiptImageNormalizer`, `ReceiptReaderResult`), Task 2 (`GeminiReceiptRequest`), existing `IReceiptReader`, `ClaudeReceiptReader.DeclinedMessage`, `ClaudeReceiptReader.TimedOutMessage`, `ReceiptReadings.CouldNotRead`
- Produces:
  - `GeminiReceiptReader : IReceiptReader`:
    - `public const string ApiKeyHeader = "x-goog-api-key";`
    - `public static readonly Uri DefaultBaseUri = new("https://generativelanguage.googleapis.com/");`
    - `public GeminiReceiptReader(HttpClient http, string apiKey, string model, ILogger<GeminiReceiptReader> logger, TimeSpan? timeout = null)`
  - `ReceiptReadQuality`:
    - `public static bool ShouldEscalate(ReceiptReaderResult first)`
  - `TwoTierReceiptReader : IReceiptReader`:
    - `public static readonly TimeSpan DefaultTotalTimeout = TimeSpan.FromSeconds(60);`
    - `public static readonly TimeSpan DefaultPrimaryTimeout = TimeSpan.FromSeconds(25);`
    - `public TwoTierReceiptReader(IReceiptReader primary, IReceiptReader? fallback, ILogger<TwoTierReceiptReader> logger, TimeSpan? totalTimeout = null, TimeSpan? primaryTimeout = null, Func<IReadOnlyList<ReceiptImage>, IReadOnlyList<ReceiptImage>>? normalizer = null)`

- [ ] **Step 1: Write failing unit tests in `GeminiReceiptReaderTests.cs` and `TwoTierReceiptReaderTests.cs`**

In `GeminiReceiptReaderTests.cs` (using a stub `HttpMessageHandler`, matching `ClaudeReceiptReaderTests.cs`):
- `Sends_x_goog_api_key_header_never_in_url_and_returns_parsed_reading` (asserts `x-goog-api-key` header matches key, `RequestUri` does NOT contain the key, returns parsed reading + token counts including `CachedInputTokens`, logs zero receipt text/amounts/key).
- `Http_errors_timeouts_and_malformed_bodies_return_failed_result_and_log_no_secrets_or_bodies` (429, 500, hanging timeout → `TimedOutMessage`, malformed 200 → `CouldNotRead`; asserts neither API key nor response body text appears in logs).
- `Caller_cancellation_propagates_OperationCanceledException`.

In `TwoTierReceiptReaderTests.cs`:
- `Taxed_canadian_receipt_and_non_receipt_stay_on_tier_one` *(Review Focus #4 — (a) `$10.00` item + `$11.30` total with 13% HST does NOT escalate; (b) `merchant=null, total=null, items=[], note="This photo is not a receipt."` does NOT escalate; primary called once, fallback called 0 times, `Escalated == false`)*.
- `Weak_reads_and_tier_one_failures_escalate_once_to_tier_two_with_combined_tokens` *(tests each trigger independently: Tier 1 failed/null reading, `total == null` on real receipt, `merchant == null` on real receipt, any item with `amount == null`, and `sum(items) > total + 0.01m` → calls Tier 2 once, returns Tier 2 reading with `Escalated == true` and summed `InputTokens`/`CachedInputTokens`/`OutputTokens`)*.
- `Tier_two_failure_preserves_tier_one_partial_reading` *(Tier 1 returned partial reading with `null` item price, Tier 2 returned HTTP 500 failure → returns Tier 1's partial reading with `Escalated == true` and combined tokens instead of discarding it)*.
- `Tier_one_timeout_leaves_budget_for_tier_two_to_succeed` *(Tier 1 hangs past `primaryTimeout = 100ms`, Tier 2 answers immediately within `totalTimeout = 2s` → succeeds via Tier 2)*.
- `Caller_cancellation_during_tier_one_propagates_without_calling_tier_two` *(Review Focus #3 — cancels caller token while Tier 1 is in flight → throws `OperationCanceledException` and asserts Tier 2 call count == 0)*.
- `Normalizes_images_once_and_reuses_normalized_bytes_across_both_tiers` *(asserts `normalizer` delegate called exactly once even when escalating from Tier 1 to Tier 2)*.

- [ ] **Step 2: Run focused unit tests to verify RED**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter "FullyQualifiedName~GeminiReceiptReaderTests|FullyQualifiedName~TwoTierReceiptReaderTests"`
Expected: FAIL (types do not exist).

- [ ] **Step 3: Implement `GeminiReceiptReader.cs`, `ReceiptReadQuality.cs`, and `TwoTierReceiptReader.cs`**

Key details:
- `GeminiReceiptReader`: per-call `HttpRequestMessage(HttpMethod.Post, GeminiReceiptRequest.EndpointPath(_model))` with `request.Headers.Add(ApiKeyHeader, _apiKey)` and `StringContent(GeminiReceiptRequest.BuildJson(images), Encoding.UTF8, "application/json")`. Never mutate `HttpClient.DefaultRequestHeaders`. Check `deadline.IsCancellationRequested` vs `cancellationToken.IsCancellationRequested` identically to `ClaudeReceiptReader`.
- `ReceiptReadQuality.ShouldEscalate(ReceiptReaderResult first)`:
  - If `first.Reading is not { } r`, return `true`.
  - If `r.Merchant is null && r.Total is null && (r.Items is null || r.Items.Count == 0) && !string.IsNullOrWhiteSpace(r.Note)`, return `false` (explicit non-receipt).
  - If `r.Total is null || string.IsNullOrWhiteSpace(r.Merchant)`, return `true`.
  - If `r.Items is { Count: > 0 }`: if any item has `Amount is null`, return `true`; if `r.Items.Sum(i => i.Amount ?? 0m) > r.Total.Value + 0.01m`, return `true`.
  - Otherwise `false`.
- `TwoTierReceiptReader`: normalize images once with `_normalizer` (default `ReceiptImageNormalizer.NormalizeAll`); link `totalDeadline` (`_totalTimeout`) and `primaryDeadline` (`_primaryTimeout` when `_fallback is not null`, else full `_totalTimeout`) to `cancellationToken`; if primary returns `OperationCanceledException` while `cancellationToken.IsCancellationRequested`, re-throw without touching fallback; otherwise if `primaryDeadline` expired while `!totalDeadline.IsCancellationRequested`, treat primary as timed out and escalate to fallback using `totalDeadline.Token`. Combine nullable token counts cleanly (`Combine(long? a, long? b) => (a, b) switch { (null, null) => null, _ => (a ?? 0) + (b ?? 0) }`).

- [ ] **Step 4: Run unit tests to verify GREEN**

Run: `dotnet test tests/BillsMinimalApi.UnitTests`
Expected: ALL unit tests PASS, 0 warnings.

- [ ] **Step 5: Commit**

```bash
git add BillsMinimalApi/Receipts/GeminiReceiptReader.cs BillsMinimalApi/Receipts/ReceiptReadQuality.cs BillsMinimalApi/Receipts/TwoTierReceiptReader.cs tests/BillsMinimalApi.UnitTests/GeminiReceiptReaderTests.cs tests/BillsMinimalApi.UnitTests/TwoTierReceiptReaderTests.cs
git commit -m "Add GeminiReceiptReader, ReceiptReadQuality heuristics, and TwoTierReceiptReader with Flash-Lite to Flash fallback" -- BillsMinimalApi/Receipts/GeminiReceiptReader.cs BillsMinimalApi/Receipts/ReceiptReadQuality.cs BillsMinimalApi/Receipts/TwoTierReceiptReader.cs tests/BillsMinimalApi.UnitTests/GeminiReceiptReaderTests.cs tests/BillsMinimalApi.UnitTests/TwoTierReceiptReaderTests.cs
```

---

### Task 4: Provider Wiring (`ReceiptOptions`, `ReceiptSetup`), Telemetry Logging, Docker & Docs

**Files:**
- Modify: `BillsMinimalApi/Receipts/ReceiptOptions.cs`
- Modify: `BillsMinimalApi/Receipts/ReceiptSetup.cs`
- Modify: `BillsMinimalApi/Endpoints/ReceiptEndpoints.cs`
- Modify: `BillsMinimalApi/appsettings.json`
- Modify: `docker-compose.yml`
- Modify: `README.md`
- Modify: `BillsMinimalApi/README.md`
- Test: `tests/BillsMinimalApi.UnitTests/ReceiptSetupTests.cs`

**Interfaces:**
- Consumes: Task 1 (`ReceiptImageNormalizer`, `ReceiptReaderResult`), Task 3 (`GeminiReceiptReader`, `TwoTierReceiptReader`), existing `ClaudeReceiptReader`, `UnconfiguredReceiptReader`
- Produces:
  - `ReceiptOptions`: `Provider` (`"Gemini"`), `GeminiModel` (`"gemini-2.5-flash-lite"`), `GeminiFallbackModel` (`"gemini-2.5-flash"`), `Model` (`"claude-sonnet-5-5"`), `GeminiApiKeyVariable = "GEMINI_API_KEY"`, `ApiKeyVariable = "ANTHROPIC_API_KEY"`
  - `ReceiptSetup.AddReceiptReading(this IServiceCollection services, IConfiguration configuration)` (plus `internal static IServiceCollection AddReceiptReading(this IServiceCollection services, IConfiguration configuration, Func<string, string?> getEnvironmentVariable)` for deterministic tests)

- [ ] **Step 1: Write failing unit tests in `tests/BillsMinimalApi.UnitTests/ReceiptSetupTests.cs`**

Cover *(Review Focus #5)*:
- `AddReceiptReading_wires_gemini_claude_unconfigured_and_rejects_unknown_provider`:
  - Default config (`Provider` omitted / `"Gemini"`) + `GEMINI_API_KEY` set → resolves `TwoTierReceiptReader` as `IReceiptReader`.
  - Default config + `GEMINI_API_KEY` missing (even if `Receipts:GEMINI_API_KEY` or `GEMINI_API_KEY` is placed inside `IConfiguration`!) → resolves `UnconfiguredReceiptReader`.
  - `Provider = "Gemini"` + `GeminiFallbackModel = ""` (or same as `GeminiModel`) + `GEMINI_API_KEY` set → resolves `TwoTierReceiptReader` (with normalization, single-tier `fallback = null`).
  - `Provider = "Claude"` + `ANTHROPIC_API_KEY` set → resolves `TwoTierReceiptReader` wrapping `ClaudeReceiptReader` (with normalization, `fallback = null`), OR `ClaudeReceiptReader` — keep it consistent and explicit (`TwoTierReceiptReader` with `fallback = null` gives Claude server-side image normalization for free too!).
  - `Provider = "Claude"` + `ANTHROPIC_API_KEY` missing → resolves `UnconfiguredReceiptReader`.
  - `Provider = "OpenAI"` (unknown) → throws `InvalidOperationException` at registration time.

- [ ] **Step 2: Run focused unit tests to verify RED**

Run: `dotnet test tests/BillsMinimalApi.UnitTests --filter FullyQualifiedName~ReceiptSetupTests`
Expected: FAIL.

- [ ] **Step 3: Implement `ReceiptOptions.cs`, `ReceiptSetup.cs`, `ReceiptEndpoints.cs`, `appsettings.json`, and `docker-compose.yml`**

Key details:
- `ReceiptSetup.cs`: register a named `HttpClient` (`"GeminiReceipts"`, `BaseAddress = GeminiReceiptReader.DefaultBaseUri`, `Timeout = Timeout.InfiniteTimeSpan` so per-call linked `CancellationTokenSource` controls Tier 1 / total deadlines cleanly without `HttpClient.Timeout` clashing!). Build `TwoTierReceiptReader` as singleton `IReceiptReader` (wrapping primary + optional fallback `GeminiReceiptReader` for Gemini, or `ClaudeReceiptReader` with `fallback = null` for Claude so both benefit from `ReceiptImageNormalizer`!).
- `ReceiptEndpoints.cs`: update the info log line to:
  `"Receipt read: {Photos} photos, model {Model}, escalated {Escalated}, {InputTokens} input tokens ({CachedInputTokens} cached), {OutputTokens} output tokens, {DurationMs} ms, readable {Readable}"` (numbers/booleans/model name only).
- `appsettings.json`: add `"Provider": "Gemini"`, `"GeminiModel": "gemini-2.5-flash-lite"`, `"GeminiFallbackModel": "gemini-2.5-flash"` under `"Receipts"` (keeping `"Model": "claude-sonnet-5-5"`).
- `docker-compose.yml`: add `GEMINI_API_KEY: ${GEMINI_API_KEY:-}` right next to `ANTHROPIC_API_KEY: ${ANTHROPIC_API_KEY:-}` under `api.environment`.

- [ ] **Step 4: Run full unit tests, full integration tests, and Blazor build**

Run:
- `dotnet test tests/BillsMinimalApi.UnitTests`
- `dotnet test tests/BillsMinimalApi.Tests`
- `dotnet build bills-frontend/BillsFrontEndBlazor --no-incremental`
Expected: ALL tests PASS (note exact final counts!), **0 warnings**, **0 errors**.

- [ ] **Step 5: Update `README.md` and `BillsMinimalApi/README.md`**

Document the two-tier Gemini default (`GEMINI_API_KEY`, `gemini-2.5-flash-lite` → `gemini-2.5-flash`, thinking off, `systemInstruction` implicit caching, `SkiaSharp` 1,600px JPEG normalization, switchable `Receipts:Provider = "Claude"` with `ANTHROPIC_API_KEY`) and update the exact final unit + integration test counts in both READMEs.

- [ ] **Step 6: Re-verify and commit**

Run `git status --short` (confirm only Task 4 files + untouched `docs/mobile-layout-follow-up.md` and `overview.png`), then commit:
```bash
git add BillsMinimalApi/Receipts/ReceiptOptions.cs BillsMinimalApi/Receipts/ReceiptSetup.cs BillsMinimalApi/Endpoints/ReceiptEndpoints.cs BillsMinimalApi/appsettings.json docker-compose.yml README.md BillsMinimalApi/README.md tests/BillsMinimalApi.UnitTests/ReceiptSetupTests.cs
git commit -m "Wire two-tier Gemini receipt scanner as default provider with Claude fallback, telemetry logging, and updated docs" -- BillsMinimalApi/Receipts/ReceiptOptions.cs BillsMinimalApi/Receipts/ReceiptSetup.cs BillsMinimalApi/Endpoints/ReceiptEndpoints.cs BillsMinimalApi/appsettings.json docker-compose.yml README.md BillsMinimalApi/README.md tests/BillsMinimalApi.UnitTests/ReceiptSetupTests.cs
```
