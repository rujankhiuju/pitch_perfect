# Open Legal, Tax and CBMS Questions

This project deliberately avoids inventing Nepali legal, tax, invoice-content, CBMS/IRD API or
accounting rules. The items below must be confirmed with the business, its accountant/auditor and
official IRD/CBMS documentation before production use. Each item links to the current placeholder
behaviour in code.

## 1. Bikram Sambat calendar data

- **Question:** Which official source should be treated as authoritative for BS month lengths and
  AD↔BS conversion, and who signs off updates for future years?
- **Current behaviour:** `src/Api/Data/bs-calendar.json` is derived from the npm package
  `nepali-date-converter@3.4.2` for BS 2000–2090 AD and marked `"verifiedAgainstOfficial": false`.
  It is the sole source of month lengths; no month lengths are hard-coded or generated. Conversion
  outside the loaded range returns a clear validation error. Replace the file with an officially
  verified dataset (or point `NepaliCalendar:CalendarPath` at one) before relying on BS dates for
  statutory records.

## 2. PAN / VAT number format and requirement

- **Question:** What is the exact legal format/validation for PAN and VAT registration numbers, and is
  PAN mandatory on invoices (even for non-VAT businesses)? Are there checksum or digit-count rules?
- **Current behaviour:** PAN and VAT number are optional strings validated as 3–30 characters
  `[A-Za-z0-9-]`; VAT number is required when "VAT registered" is selected (TODO in
  `src/Modules/Identity/SetupAndSettingsService.cs`). Setup requires display name, legal name,
  address and phone. No checksum validation is implemented.

## 3. VAT rate, pricing and tax treatment

- **Question:** Confirm applicable VAT rates (the setup wizard only pre-fills an editable default of
  13%), whether prices are normally VAT-inclusive or exclusive, treatment of exempt/zero-rated goods,
  discounts, round-off rules and whether per-line round-then-sum matches IRD expectations.
- **Current behaviour:** configurable default VAT rate (0–100, 2 dp), per-line VAT calculation with
  half-away-from-zero rounding to 2 dp and summation of rounded line values; prices may be inclusive
  or exclusive per store preference (`pricesVatInclusive`). The prefilled `13` is a UI convenience
  default, not a hard-coded tax rule.

## 4. CBMS / IRD API contract

- **Question:** What is the official CBMS/IRD API (endpoint URLs per environment, authentication and
  credential provisioning, TLS/certificate requirements, request/response payload schema, mandatory
  fields, invoice/credit-note submission versus return/void flows, acknowledgement codes and error
  handling, retry/idempotency semantics, rate limits, sandbox access)?
- **Current behaviour:** `CbmsClient` is a placeholder: it POSTs the stored payload JSON to the
  configured per-organisation endpoint using HTTP Basic auth, sets an `X-IMS-Message-Type` header, and
  treats HTTP `101` and any `2xx` as delivered with no retry. Payloads contain internal identifiers,
  document numbers, timestamps, amounts, and the identity snapshot. Outbox infrastructure (same
  transaction enqueue, worker backoff with jitter, max attempts, dead-letter, encrypted credentials,
  redacted request/response storage) is implemented and tested against a fake handler, but the real
  IRD payload schema/response handling is **not** implemented and must not be assumed final.

## 5. Invoice numbering, series and legal invoice contents

- **Question:** Are there statutory requirements for invoice numbering, series naming, fiscal-year
  labelling, gap-free sequences, cancellation/void handling, credit note formats, retention periods,
  or mandatory printed fields (e.g. PAN/VAT numbers, invoice title, "Tax Invoice" wording, purchaser
  details, IRD registration references)? Is the 3-digit fiscal-year end format acceptable?
- **Current behaviour:** internal format `{SERIES}-{YYYY}-{YYY}-{SEQ:000000}` (e.g.
  `INV-2083-084-000001`), gap-free online allocation per org/branch/series/fiscal year, reserved
  blocks for offline with cancelled numbers never reused; receipt prints saved store identity
  (snapshot), PAN, VAT number when VAT-registered, header note, invoice details, VAT summary, hash,
  and a snapshot footnote. Void = full credit note while the invoice row remains posted. Any legal
  invoice layout/content requirements are unresolved.

## 6. Tax reporting and filing

- **Question:** What periodic returns/books/annexures must the system produce for IRD (VAT return,
  sales register, purchase register, credit note register, stock reports, CBMS reconciliation), and in
  what format/frequency? Is real-time or near-real-time reporting mandatory for all taxpayers?
- **Current behaviour:** reporting views and endpoints provide operational sales summaries, daily
  sales, outstanding credit and negative stock. No statutory IRD return/filing format is implemented.

## 7. Accounting treatment and chart of accounts

- **Question:** Should the default chart of accounts (1000 Cash, 1010 Bank, 1100 AR, 1200 Input VAT,
  2000 AP, 2100 VAT Payable, 4000 Sales Revenue, 4100 Sales Returns, 5000 Purchases) and automatic
  journal mappings match the business's/accountant's policy? How should void/refund payouts (cash vs
  AR), round-off differences, credit notes and purchase bills be posted? Is double-entry accounting
  required for this deployment at all?
- **Current behaviour:** automatic system accounts and journals are posted from domain events using
  the mapping above; accounts are provisioned lazily; journals are immutable. This is an
  implementation default, not legal/accounting advice.

## 8. CBMS credential provisioning and data protection

- **Question:** What are IRD's rules for storing/rotating CBMS credentials, data residency, encryption
  key management and audit retention? Are there breach-notification or privacy-law obligations?
- **Current behaviour:** credentials encrypted with ASP.NET Core Data Protection (keys stored on the
  local filesystem by default unless configured externally), decrypted only at send, never returned
  or logged. Production should configure a persistent, access-controlled key ring and secret store.

## 9. Receipt and print requirements

- **Question:** Are 58 mm / 80 mm widths, bilingual Nepali/English receipts, logo/header text, or
  particular paper/printing rules required or restricted? What must a customer receipt contain versus
  an abridged tax invoice?
- **Current behaviour:** receipt width configurable 58 or 80 mm; UI supports English and Nepali;
  store header/note/logo come entirely from user-configured settings. No legal receipt certification
  is claimed.

## 10. Other regulatory / localization questions

- **Currency/locale:** The UI assumes NPR with `Rs.` formatting and en-US/en-GB/ne-NP number and date
  formats. Confirm required currency display, Nepali digit/localization and rounding conventions.
- **Regulated business types:** Setup offers retail, grocery, pharmacy, hardware, electronics and
  other, but no sector-specific compliance (e.g. pharmacy batch/expiry controls, weighbridge/weights
  and measures) is implemented; confirm whether any is required.
- **Record retention:** Confirm statutory retention periods and immutability requirements for
  invoices, stock ledgers, journals and audit logs (currently append-only at the database level with no
  purge/archival policy).

## 11. Known implementation TODOs related to open questions

- `src/Modules/Identity/SetupAndSettingsService.cs` — PAN/VAT format validation TODO.
- `src/Api/Outbox/CbmsClient.cs` — placeholder CBMS HTTP adapter documented in source; real IRD API
  contract pending.
- `src/Api/Data/bs-calendar.json` — `verifiedAgainstOfficial: false`; official calendar verification
  pending.
