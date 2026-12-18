# GnOuGo.Document.Mcp

MCP (Model Context Protocol) stdio server for reading and writing document files.

## MCP protocol compatibility

This stdio server uses the C# MCP SDK `2.4.0` with automatic protocol negotiation. Launch the built apphost, or use `dotnet GnOuGo.Document.Mcp.dll`; do not put `dotnet run` on an MCP stdio transport because CLI output can corrupt the JSONL stream.

`document_write` publishes a successful structured-output schema: `success` is true,
`filePath` and `filePathAbsolute` are nonempty strings, and `bytesWritten` is a
nonnegative integer. The producer checks these receipt guarantees before returning.
`relativePath` retains its original nullability. The C# host result API is unchanged.
Failures use `isError: true` with the complete original JSON error in text content;
they do not supply an invalid success-shaped `structuredContent`. Clients must refresh
discovery and handle the MCP error channel before consuming successful outputs. Existing
workflows and approvals are not rewritten; changed contract fingerprints require review.

## Supported Formats

| Format | Read | Write |
|--------|------|-------|
| PDF    | ✅ (text extraction via PdfPig) | ✅ (plain text or auto-detected Markdown) |
| DOCX   | ✅ (paragraphs, tables, headings) | ✅ (plain text or auto-detected Markdown) |
| XLSX   | ✅ (worksheet cells, markdown tables or plain text) | ✅ (ordered rows or legacy delimited text) |
| PPTX   | ✅ (slides → markdown) | ❌ |
| TXT, MD, CSV, JSON, XML, YAML | ✅ | ✅ |

For exact workbook readback, call `document_read` with `format="cells"`.
Each worksheet section has an ordered `rows` matrix of stored cell values.
Strings retain whitespace and line breaks. Empty strings stay empty, absent
cells are null, and omitted worksheet rows appear as empty arrays. The read
and write tool schemas both accept a string or null at each cell position. Numeric
and formula cells expose their stored value, including any cached formula
result. Formulas run only in spreadsheet software. The reader returns an
error if a worksheet exceeds 500 rows or the workbook exceeds 100,000 cell
positions. The markdown and plain formats continue to return section text.

## MCP Tools

| Tool | Description |
|------|-------------|
| `document_get_policy` | Returns active policy (roots, extensions, limits) |
| `document_list` | Lists allowed files in a directory |
| `document_read` | Reads document sections as markdown or plain text, or returns ordered XLSX cells |
| `document_write` | Writes or appends content to a file, creating missing parent directories inside allowed roots (generates DOCX/XLSX for Office formats) |
| `document_publish` | Streams an explicitly granted file to Files. Returns its tenant, file ID, name, size, SHA-256, expiry and download path after stored-byte verification. |
| `document_release_temporary` | Releases host-staged temporary copies in an execution's private directory. Takes no target arguments. Available only for a host-configured release grant. |

Files verifies the encrypted object through its tenant-bound read path before issuing the upload receipt. The publisher hashes the source during upload and checks the receipt against that stream. Use the returned path for the caller's independent download. A lost response leaves the upload outcome uncertain. Recover the invocation receipt when available. An unresolved POST needs reconciliation before another upload. Unclaimed uploads expire through Files retention.

An isolated execution host can enable `Document:EnableTemporaryRelease` for its dedicated MCP process and supply `TemporaryRunDirectory` and `TemporaryFiles` in the same section. Each grant names a direct child and the SHA-256 of the copy the host staged. The host owns the directory, controls its writers and binds the process to the tenant and execution. Only grant temporary copies created for that owner. A workflow can call release from its cleanup scope. On a partial release, retrying checks the remaining copies and accepts already absent files. Published objects, owner grants and retained evidence use their existing retention policies.

Set `Document:EnablePublication` to `true` when the host authorizes delivery. Configure `Document:PublicationFiles` with exact file paths, `Document:FilesOrigin` with the receiving loopback HTTP(S) origin, and `Document:FilesTenantId` with the intended Files tenant. Existing workspace, extension and size restrictions apply. A linked file or parent is ineligible. The workflow returns the successful receipt's same-origin `downloadPath` to its caller. The Files service encrypts the upload and sets its expiry.

The publisher opens the source once and compares its stream length with `sizeBytes` on the HTTP 201 receipt. It checks the file name, tenant and returned file ID before exposing the reference. The caller can then download that reference and independently compare the bytes with the original and the Files manifest.

`document_write` includes the current `document_get_policy` values in its MCP tool description when clients list tools: allowed roots, allowed extensions, default working directory, and max file size. Use those values when selecting a target. Read policy separately when the workflow needs additional or refreshed settings. For XLSX, pass ordered arrays of exact strings or null cells to `rows`, with any requested header as the first row.

Document paths may target normal visible content below the configured workspace, including workflow-owned output below `workflows/<purpose-specific-name>`. The `.GnOuGo/` subtree is reserved for GnOuGo-managed state and is rejected for reads and writes. Recursive `document_list` results omit that reserved tree.

### Incremental writes for LLM workflows

`document_write` has an `append` parameter. The default is `false`, which preserves the existing overwrite/create behavior. When sections become available incrementally, use the following sequence. If all rows are ready, submit them in one write.

1. Call `document_write` once with `append=false` to initialize the target document.
2. Call `document_write` repeatedly with `append=true` as each section is produced.

This avoids asking the LLM to hold and resend one large final document payload, which can exceed the model context window. `append=true` requires the file to already exist so workflow mistakes fail early.

Append support by format:

| Format | Append behavior |
|--------|-----------------|
| DOCX | Appends new Markdown/plain-text content to the existing document body |
| XLSX | Appends rows to the first worksheet |
| PDF | Regenerates a readable PDF from existing extracted text plus new content |
| TXT, MD, CSV, JSON, XML, YAML | Appends text exactly as provided |

## DOCX Markdown Output

When `document_write` targets a `.docx` file, the server detects Markdown-like input automatically and converts common Markdown structures to Word/OpenXML structures:

- `#` through `######` headings become Word heading styles.
- `-`, `*`, and `+` list items become bullet lists.
- `1.` / `1)` list items become numbered lists.
- `**bold**`, `*italic*`, and inline `` `code` `` become formatted Word runs.
- `[text](https://example.com)` and relative links become Word hyperlinks.
- `>` blockquotes become quote-styled paragraphs.
- `---`, `***`, `___`, and `===`-style separator lines become horizontal separators.
- fenced code blocks use a monospace code style.
- Markdown tables become Word tables, including inline formatting inside cells and tables with or without outer `|` characters.

Plain text content still writes as one paragraph per line.

## PDF Markdown Output

When `document_write` targets a `.pdf` file, the server generates a readable A4 PDF with automatic Markdown rendering for headings, lists, emphasis, inline code, links, blockquotes, fenced code blocks, tables, and separator lines. Links are rendered as readable link text with their URL visible when useful.

PdfPig's PDF writer supports Standard 14 fonts and ASCII text. Non-ASCII characters are normalized to ASCII equivalents where possible for generated PDFs.

## Build

```bash
dotnet build src/GnOuGo.Document.Mcp/
```

## Test

```bash
dotnet test tests/GnOuGo.Document.Mcp.Tests/
```

## Run

```bash
dotnet src/GnOuGo.Document.Mcp/bin/Debug/net11.0/GnOuGo.Document.Mcp.dll
```

## Native AOT Publish (win-x64)

```bash
dotnet publish src/GnOuGo.Document.Mcp/GnOuGo.Document.Mcp.csproj -c Release -r win-x64 --self-contained true -p:PublishAot=true -p:PublishTrimmed=true
```

## Bundled Agent publishes

`GnOuGo.Document.Mcp` is also bundled by:

- `GnOuGo.Agent.Server` publishes under `tools/GnOuGo.Document.Mcp/`
- `GnOuGo.Agent.Desktop` publishes under `tools/GnOuGo.Document.Mcp/`

This allows packaged agent/server builds to start the document MCP server without requiring the source tree.

## Configuration (`appsettings.json`)

```json
{
  "Document": {
    "DefaultWorkingDirectory": "GnOuGo",
    "MaxFileSizeBytes": 52428800,
    "AllowedExtensions": [".pdf", ".docx", ".xlsx", ".pptx", ".txt", ".md", ".csv", ".json", ".xml", ".yaml", ".yml"],
    "AllowedWorkingRoots": []
  }
}
```

## Libraries

- **DocumentFormat.OpenXml** — DOCX, XLSX, PPTX reading and writing
- **PdfPig** — PDF text extraction
- **ModelContextProtocol** — MCP stdio transport

### Exact XLSX rows

`document_write` accepts exactly one of legacy `content` or optional `rows`.
`rows` is an ordered array of string/null cell arrays and requires an `.xlsx`
target. Supply headers as the first row when required. Strings remain literal:
no trimming, delimiter splitting, numeric conversion or formula evaluation.
Empty strings, blank null cells, blank rows and repeated rows keep their positions.
CR/LF, tabs, Unicode and leading/trailing spaces survive workbook round-trips.

Structured rows are validated before writing. Unsupported XML characters, denied
paths, mismatched arguments and oversized data fail without replacing the target.
Writes and appends prepare a temporary workbook in the authorized directory and
publish it only after the existing file-size check. Legacy text splitting/trim
behavior and the original C# overload remain available. Typed workflow projections
can bind rows directly, without a formatting inference call.
