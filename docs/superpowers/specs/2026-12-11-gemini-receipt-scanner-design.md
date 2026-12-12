# Two-Tier Gemini Receipt Scanner & Image Optimization (Project 6)

**Date:** 2026-12-11
**Status:** Draft — awaiting owner approval
**Branch (planned):** `gemini-receipt-scanner` (off `main`)

## 1. Intent & Why

Currently [ClaudeReceiptReader.cs](../../../BillsMinimalApi/Receipts/ClaudeReceiptReader.cs) reads receipts with Claude Sonnet (`~$3/M` input, `~$15/M` output — roughly `$0.01–$0.02` per scan). Moving receipt scanning behind a subscription product needs per-scan AI cost to sit well under a fraction of a cent without giving up accuracy on Canadian receipts (GST/HST/PST/QST, ambiguous numeric dates, multi-photo grocery receipts).

Switching the default reader to a two-tier Gemini setup (**Gemini 2.5 Flash-Lite** first at `$0.10/$0.40` per 1M tokens, escalating once to **Gemini 2.5 Flash** at `$0.30/$2.50` per 1M tokens only when Tier 1 returns a failed or weak read) with thinking disabled, implicit prefix caching via `systemInstruction`, and server-side image normalization cuts average receipt cost by ~10–30× (`~$0.0003–$0.0015/scan`) while keeping [ClaudeReceiptReader.cs](../../../BillsMinimalApi/Receipts/ClaudeReceiptReader.cs) switchable via configuration.

## 2. Goals, Non-Goals & Anti-Goals

**Goals:**
- Add a direct Gemini REST reader (`HttpClient`, no heavy AI SDK dependency) calling `gemini-2.5-flash-lite` first and escalating once to `gemini-2.5-flash` on failure or weak-read signals.
- Disable reasoning tokens (`thinkingConfig: { thinkingBudget: 0 }`) on both tiers.
- Place `ReceiptRequest.Instructions` in Gemini's top-level `systemInstruction` ahead of image parts so Gemini's automatic implicit prefix caching applies across scans.
- Add server-side image normalization (`SkiaSharp`, MIT license): apply EXIF orientation, downscale images wider/taller than `1,600px` on the longest edge, and re-encode oversized or non-JPEG uploads as JPEG quality 80 before calling the vision model.
- Keep `ClaudeReceiptReader` available via `Receipts:Provider = "Claude"` + `ANTHROPIC_API_KEY`; make `"Gemini"` + `GEMINI_API_KEY` the default.
- Preserve existing `IReceiptReader`, `RawReceiptReading`, `/restapi/receipts/read` HTTP contract, and Blazor UI unchanged.

**Non-Goals:**
- Subscription gating, Stripe billing, or per-user monthly scan quotas (Project 8).
- Moving stored receipt photos from Postgres `bytea` to Cloudflare R2/S3 (Project 7).
- Modifying Blazor's `ReceiptScanSheet.razor` (it already downscales browser uploads to `1,600px` JPEG).
- Explicit Gemini context-cache lifecycle APIs (`cachedContents`): `ReceiptRequest.Instructions` is ~650 tokens, below Gemini's 1,024-token minimum for explicit caches; `systemInstruction` implicit caching requires zero cache-TTL plumbing.

**Anti-Goals:**
- Triggering Tier 2 escalation on normal taxed Canadian receipts (`sum(items) < total` is expected because GST/HST/PST/QST and tip are excluded from `items`).
- Passing `GEMINI_API_KEY` in a URL query string (`?key=...`), logging keys, or logging any receipt content (merchants, items, notes, amounts).
- Returning HTTP `500` on corrupt image bytes or upstream Gemini errors/timeouts.

## 3. Approaches Considered

| Approach | Summary | Trade-offs |
| :--- | :--- | :--- |
| **A. Direct Gemini REST `HttpClient` + two-tier fallback, keeping Claude switchable *(Chosen)*** | Typed `HttpClient` against Gemini `v1beta/models/{model}:generateContent` using `x-goog-api-key` header; `TwoTierReceiptReader` escalates Flash-Lite → Flash; `SkiaSharp` (MIT) normalizes images before model calls. | Zero new AI SDK bloat, trivial deterministic unit testing via `HttpMessageHandler`, keeps Claude available for comparison/fallback. We maintain ~80 lines of Gemini JSON mapping. |
| **B. Official `Google.GenAI` SDK, removing Claude** | Install `Google.GenAI` NuGet and delete `Anthropic` + `ClaudeReceiptReader`. | Drops Anthropic dependency, but pulls in Google's SDK tree and removes config-based rollback to Claude. |
| **C. Cross-provider fallback (`Flash-Lite` → `Claude Haiku 4.5`)** | Try Gemini Flash-Lite first, fall back to Claude Haiku 4.5. | Requires managing two paid API keys in every environment and costs ~2× more on fallbacks than Gemini 2.5 Flash. |

**Image library call (builder choice noted for approval):** `SkiaSharp` + `SkiaSharp.NativeAssets.Linux.NoDependencies` (pure MIT license, works on Apple Silicon macOS and Debian `aspnet:10.0` containers) rather than `SixLabors.ImageSharp` (whose v3.2+ split license enforces a build-time `sixlabors.lic` key file and has a `$1M` commercial revenue threshold).

## 4. Design

### 4.1 Configuration & Provider Wiring (`ReceiptOptions`, `ReceiptSetup`, `appsettings.json`, `docker-compose.yml`)

- `ReceiptOptions`:
  - `Provider`: `"Gemini"` (default) or `"Claude"` (case-insensitive; invalid value fails fast at startup).
  - `GeminiModel`: `"gemini-2.5-flash-lite"` (Tier 1).
  - `GeminiFallbackModel`: `"gemini-2.5-flash"` (Tier 2; if blank or equal to `GeminiModel`, runs single-tier only).
  - `Model`: `"claude-sonnet-5-5"` (existing Claude setting, preserved).
  - `GeminiApiKeyVariable = "GEMINI_API_KEY"` and `ApiKeyVariable = "ANTHROPIC_API_KEY"` — read strictly from `Environment.GetEnvironmentVariable(...)`, never `IConfiguration`.
- `ReceiptSetup.AddReceiptReading`:
  - Validates `Provider` (`Gemini` or `Claude`).
  - If the active provider's env var is missing/whitespace, registers `UnconfiguredReceiptReader` (same graceful behavior as today).
  - When `Provider == "Gemini"` and `GEMINI_API_KEY` is present: registers `ReceiptImageNormalizer`, a typed `HttpClient` for `GeminiReceiptReader` (base URI `https://generativelanguage.googleapis.com/`), and wires `TwoTierReceiptReader` (wrapping Flash-Lite → Flash) as `IReceiptReader`.
  - `docker-compose.yml` passes `GEMINI_API_KEY: ${GEMINI_API_KEY:-}` alongside `ANTHROPIC_API_KEY: ${ANTHROPIC_API_KEY:-}`.

### 4.2 Server-Side Image Normalization (`ReceiptImageNormalizer`)

- Runs on `IReadOnlyList<ReceiptImage>` inside the model-reading pipeline before encoding base64 for the model (stored expense photos on `POST /restapi/expenses/{id}/photos` remain untouched).
- For each `ReceiptImage`:
  1. Inspect with `SKCodec` to read pixel dimensions and EXIF `EncodedOrigin`.
  2. If `SKCodec` cannot decode the bytes (e.g., malformed bytes or tiny test stubs), return the original `ReceiptImage` unchanged (never throw `500`).
  3. Skip re-encoding if the image is already `image/jpeg`, `EncodedOrigin == TopLeft`, `max(width, height) <= 1600`, and `Bytes.Length <= 250 * 1024` (avoids double-compressing already-shrunk Blazor phone JPEGs).
  4. Otherwise decode, apply EXIF orientation, proportionally downscale if `max(width, height) > 1600`, and encode as `image/jpeg` at quality `80`. If re-encoded bytes are unexpectedly larger than the original already-oriented JPEG, keep the smaller original.

### 4.3 Gemini REST Request & Reader (`GeminiReceiptRequest`, `GeminiReceiptReader`)

- Endpoint: `POST v1beta/models/{model}:generateContent`
- Auth header: `x-goog-api-key` attached on the `HttpRequestMessage` (never in the URL).
- Request body:
  - `systemInstruction`: `{ parts: [{ text: ReceiptRequest.Instructions }] }`
  - `contents`: `[{ role: "user", parts: [ ...{ inlineData: { mimeType, data: base64 } }, { text: "Read this receipt." } ] }]`
  - `generationConfig`:
    - `thinkingConfig: { thinkingBudget: 0 }`
    - `responseMimeType: "application/json"`
    - `responseJsonSchema`: matches `RawReceiptReading` (`merchant`, `date`, `dateOrderClear`, `total`, `category` enum, `items[]` of `{ name, amount }`, `note`) using JSON Schema types supported by Gemini `responseJsonSchema`.
    - `maxOutputTokens: 8192`
- Response parsing:
  - Reads `candidates[0].finishReason` and `candidates[0].content.parts`.
  - Maps safety/policy refusals (`SAFETY`, `RECITATION`, `PROHIBITED_CONTENT`, `BLOCKLIST`, `SPII`, `IMAGE_SAFETY`) to `ReceiptReaderResult.Failed(DeclinedMessage, ...)`.
  - Parses JSON text with `ReceiptRequest.Parse(json)` (reusing the exact same deserializer as Claude).
  - Extracts `usageMetadata.promptTokenCount`, `candidatesTokenCount`, and `cachedContentTokenCount`.
  - Catches `HttpRequestException`, `JsonException`, and timeout `OperationCanceledException` (re-throwing only when the caller's `CancellationToken` was cancelled) — logs only HTTP status code or exception type, never keys or bodies.

### 4.4 Two-Tier Escalation (`TwoTierReceiptReader` & `ReceiptReadQuality`)

- Total budget matches existing `ClaudeReceiptReader.Timeout` (`60s`), with Tier 1 capped at `25s` so a sluggish Flash-Lite call leaves at least `35s` for Tier 2 Flash.
- Runs `ReceiptImageNormalizer` once before Tier 1 so normalized bytes are reused if Tier 2 runs.
- Pure `ReceiptReadQuality.ShouldEscalate(ReceiptReaderResult first)` returns `true` when:
  1. `first.Reading is null` (API error, timeout, refusal, or invalid JSON); OR
  2. `first.Reading` is a weak read on a real receipt:
     - **Not-a-receipt guard:** If `merchant is null && total is null && items.Count == 0 && !string.IsNullOrWhiteSpace(note)`, return `false` (do not pay for Tier 2 on a non-receipt photo).
     - Otherwise return `true` if:
       - `total is null` or `string.IsNullOrWhiteSpace(merchant)`; OR
       - Any item in `items` has `amount is null`; OR
       - Sum of non-null item amounts `> total + 0.01m` (impossible unless a price or total was misread; `sum(items) < total` is normal on taxed Canadian receipts and does **not** escalate).
- When escalating:
  - Calls Tier 2 (`gemini-2.5-flash`) with the remaining deadline.
  - Sums `InputTokens`, `CachedInputTokens`, and `OutputTokens` across both attempts and sets `Escalated = true` on `ReceiptReaderResult` so logs reflect actual spend.
  - If Tier 2 succeeds, returns Tier 2's reading with `Model = fallbackModel`.
  - If Tier 2 fails and Tier 1 had a partial reading (`first.Reading is not null`), returns Tier 1's partial reading rather than discarding it.

### 4.5 Telemetry & Privacy (`IReceiptReader`, `ReceiptEndpoints.cs`)

- Extend `ReceiptReaderResult` with optional trailing parameters `long? CachedInputTokens = null, bool Escalated = false` (backward-compatible with all existing callers and tests).
- Update `ReceiptEndpoints.cs` log line to include `{CachedInputTokens}` and `{Escalated}` alongside `{Photos}`, `{Model}`, `{InputTokens}`, `{OutputTokens}`, `{DurationMs}`, `{Readable}` — strictly numbers, model name, and booleans, never receipt content or API keys.

## 5. Verification Plan

- **Unit tests (`tests/BillsMinimalApi.UnitTests/`):**
  - `ReceiptImageNormalizerTests`: oversized PNG/JPEG downscales to `<= 1600px` JPEG; EXIF rotated image auto-orients; small oriented JPEG passes through untouched; corrupt bytes pass through safely without throwing.
  - `GeminiReceiptRequestTests`: builds valid JSON with `systemInstruction`, `thinkingBudget: 0`, `responseMimeType`, `responseJsonSchema`, `inlineData` parts; parses valid response, `cachedContentTokenCount`, safety refusals, and malformed JSON.
  - `GeminiReceiptReaderTests`: fake `HttpMessageHandler` verifies `x-goog-api-key` header (and no key in URL), happy path, HTTP 429/500 failure result, timeout handling, and cancellation propagation.
  - `TwoTierReceiptReaderTests`: clean Tier 1 stays single-call; Canadian taxed receipt (`sum(items) < total`) does **not** escalate; non-receipt photo does **not** escalate; Tier 1 failure, null `total`, null `merchant`, null item price, and `sum(items) > total` all escalate once to Tier 2 with combined tokens; Tier 2 failure preserves Tier 1 partial reading.
  - `ReceiptSetupTests`: default Gemini registration when `GEMINI_API_KEY` set, Claude when `Provider=Claude` + `ANTHROPIC_API_KEY`, `UnconfiguredReceiptReader` when active key missing, invalid provider throws at startup.
- **Full regression:** `dotnet test tests/BillsMinimalApi.UnitTests`, `dotnet test tests/BillsMinimalApi.Tests`, `dotnet build bills-frontend/BillsFrontEndBlazor --no-incremental` (0 warnings).
- **Optional live smoke test:** If the owner provides a `GEMINI_API_KEY` locally, run one real receipt scan to confirm Gemini `v1beta` `responseJsonSchema` + `thinkingBudget: 0` + `usageMetadata` end-to-end.
