# Image Structured Vision Workflow

**Date:** 2026-04-26  
**Status:** Proposed design

---

## 1. Problem

Some image-first documents, especially table-like screenshots, scans, grids, and forms, lose their spatial meaning when the pipeline reduces them to plain extracted text first.

Example failure mode:

1. Image is processed with a generic vision OCR pass.
2. OCR text is extracted, but row and column alignment is degraded.
3. Classification succeeds because the document topic is still recognizable.
4. Structured extraction runs from text plus skill instructions.
5. The skill cannot reliably reconstruct the original table geometry, so extracted fields are wrong or incomplete.

This is especially relevant for documents like `back01.png` where positional structure is part of the meaning.

---

## 2. Current Workflow

The current image-oriented path is effectively:

`image -> vision OCR/text extraction -> classify -> skill + extracted text -> structured JSON`

This works for many documents, but it is weak for tables and layout-sensitive images because structured extraction no longer sees the original visual structure.

---

## 3. Proposed Workflow

For selected skills, add a second-pass structured extraction mode that uses the original image again after classification:

`image -> vision OCR/text extraction -> classify -> skill + original image via vision -> structured JSON`

The intent is not to replace the first vision pass.
The first pass still provides OCR-like text for:

1. classification,
2. fallback extraction,
3. indexing/search,
4. general pipeline compatibility.

The new step would only replace the structured-extraction stage for skills that explicitly opt into this behavior.

---

## 4. Why This Helps

Structured extraction from the original image is more likely to preserve:

1. row and column alignment,
2. grouped headers,
3. table cell associations,
4. labels placed above or beside values,
5. multi-column forms where pure text order is ambiguous.

This is a better fit for invoices, spreadsheet-like screenshots, score tables, forms, and any document where layout carries meaning.

---

## 5. Skill-Level Control

The feature should be skill-controlled, not global.

Reason:

1. Vision calls are slower and more expensive than text-only extraction.
2. Most skills do not need this path.
3. The best trigger is semantic, not just file type. Some images are simple and work fine with OCR text alone.

### Recommended configuration surface

Use a skill-body option or dedicated markdown section, not YAML frontmatter.

Reason:

1. The current skill contract intentionally keeps YAML frontmatter narrow.
2. Existing loading and sanitization logic assumes frontmatter contains only `name`, `description`, `documentTypes`, and optional `version`.
3. Expanding frontmatter would ripple through skill generation, sanitization, editing, and validation.

### Recommended direction

Add a small machine-readable section inside the markdown body, for example a dedicated `File Sentinel Options` block that can later be parsed without changing the YAML contract.

The exact syntax is still open, but the capability should express:

1. `enabled for structured extraction`,
2. `only when source is image or image-like PDF`,
3. optional hint that the skill is layout-sensitive or table-oriented.

---

## 6. Suggested Runtime Rules

The second-pass vision extraction should run only when all of these are true:

1. The file category is `Image`, or the document is explicitly treated as image-first.
2. Classification selected a skill that opts into structured-vision mode.
3. The original image bytes are still available.
4. A vision-capable model is configured.

Recommended behavior:

1. Run normal OCR/text extraction first.
2. Use extracted text for classification and fallback.
3. After skill selection, run structured extraction from the original image using the selected skill instructions as the vision prompt context.
4. If the structured-vision pass fails, fall back to the current text-based structured extraction path.

---

## 7. Prompting Intent

The second-pass vision prompt should be different from generic OCR.

It should tell the model to:

1. preserve table structure,
2. map headers to the correct rows/cells,
3. follow the selected skill's extraction schema,
4. prefer visual layout over guessed text order,
5. return structured JSON only.

This is the core advantage over the current OCR-first path.

---

## 8. Guardrails

To keep the workflow safe and maintainable:

1. Keep it opt-in per skill.
2. Keep the current text-based path as the fallback.
3. Log clearly when structured-vision mode is used.
4. Track timing separately because this path will be slower.
5. Avoid enabling it for every image by default.

---

## 9. Implementation Notes For Future Work

The cleanest future seam is likely the structured extraction stage in `FileProcessingPipeline`, not the generic `ImageContentExtractor`.

Reason:

1. classification must still happen before the skill is known,
2. the decision is skill-dependent,
3. the feature changes only the structured extraction phase, not the initial OCR phase.

Future implementation will likely need:

1. a small parser for the skill-body option,
2. a structured-vision extraction helper that uses `ILlmService.GenerateWithVisionAsync(...)`,
3. fallback wiring back to the existing text-based `ExtractStructuredAsync(...)` path,
4. tests covering image-specific and fallback behavior.