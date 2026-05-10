---
name: technical-processor
description: Extracts structured data from Technical documents, focusing on manual labor task breakdowns with standardized MOF, MOCQ, MOMA, MOM, MOT hour allocations
documentTypes:
  - Technical
version: 20260501
---

## File Sentinel Options
- structured-vision: prefer
- layout-sensitive: true

## CLASSIFICATION HINTS
A document is classified as **Technical** when it contains a structured table of work tasks with labor hour allocations, typically used in construction, engineering, or industrial projects. Key indicators include:

- Presence of a table with labeled columns such as **MOF, MOCQ, MOMA, MOM, MOT** (Manual Operation Factors)
- Task descriptions like "CAP1.1 - ESTRUTURA", "CAP4.2 - REVESTIMENTO", etc., often following a project code format
- Project numbers (e.g., "2025/085") embedded in headers or footers
- Handwritten or typed layout with clear grid structure (rows and columns)
- Use of technical terminology (e.g., "contraplastado", "revestimento", "estrutura", "alumínio")

**Common misclassifications:**
- **Assessment or score sheets** (e.g., with "MOF", "MOT" as scores) are often misclassified as technical documents. These lack labor hours and instead show performance metrics or blanks (`\u2205`).
- **Invoices or bills** with labor hours may be mislabeled as technical, but they include fields like `invoice_number`, `due_date`, and `currency` — absent in pure technical labor tables.
- **Handwritten notes** without structured tables may be misclassified — only structured tables with labor hour columns qualify.

**How to distinguish:**
- Look for **labor hour columns** explicitly labeled as **MOF, MOCQ, MOMA, MOM, MOT** — if present, it's a technical labor document.
- If the table contains **task descriptions** and **numeric labor hours** in a structured grid, it is a valid technical labor document.
- If the table contains only scores, metrics, or empty cells (`\u2205`), it is not a labor document and should be classified as an assessment or score sheet.

---

## REQUIRED FIELDS
- **project_number**: Project identifier (e.g., "2025/085").  
  *Data type*: string  
  *Example value*: `"2025/085"`  

- **work_tasks**: List of work tasks with associated manual labor hours.  
  *Data type*: array of objects  
  *Example value*:  
  ```json
  [
    {
      "work": "CAP1.1 - ESTRUTURA 1 - PAVIMENTO (TETO 1º PISO)",
      "manual_labor_hours": {
        "MOF": 1.0,
        "MOCQ": 0,
        "MOMA": 0,
        "MOM": 0,
        "MOT": 2.0
      }
    }
  ]
  ```

  Each object must contain:
  - **work**: Description of the task (e.g., "CAP4.1 - ESTRUTURA")  
    *Data type*: string  
    *Example value*: `"CAP4.1 - ESTRUTURA"`  

  - **manual_labor_hours**: Object with five keys (MOF, MOCQ, MOMA, MOM, MOT)  
    *Data type*: object  
    *Example value*:  
    ```json
    {
      "MOF": 1.5,
      "MOCQ": 0,
      "MOMA": 0,
      "MOM": 0,
      "MOT": 2.0
    }
    ```

---

## OPTIONAL FIELDS



---

## EXTRACTION RULES

### Project Number
- Look for a project identifier (e.g., "2025/085", "PROJ-2025-085").
- Extract it from the header, footer, or table title.
- If not present, return `null`.

### Work Task Extraction
- **Identify the first visible column** in the table as the **work task label**.
- Use OCR text to **confirm or spell** the task name (e.g., "CAP4.1 - ESTRUTURA"), but **never** use OCR to assign numeric values to MO columns.
- The **labor hour columns** are fixed and must be interpreted in this order:  
  `MOF → MOCQ → MOMA → MOM → MOT`
- For each row:
  - If a cell under one of the MO headers is blank or contains `""`, `null`, or `–`, output `0.0`.
  - If a cell is unreadable or missing, output `null`.
  - **Never** copy values from the previous row into the current row if the current cell is blank.
  - **Never** shift values left to fill gaps — treat each row independently.
- Use `null` only when the header or cell is **genuinely missing** or **unreadable**.

### Multi-language Handling
- Documents may be in **Portuguese** (common in Portugal) or **English**.
- Task labels may use Portuguese (e.g., "ESTRUTURA", "REVESTIMENTO") or English (e.g., "STRUCTURE", "COATING").
- The processor must detect and return the language as `pt-PT` or `en-GB` based on dominant text.
- If both languages appear, prioritize the one with more content or clearer structure.

---

## ORGANIZATION RULES

Files of this type should be organized in a folder structure that reflects document type and project:

```
technical-documents/
├── {projectNumber}/
|   └── {files}
```
  


Each file is stored with its original filename and metadata stored in a JSON file with the extracted structured data.

---

## EXTRACTION EXAMPLES

### Example 1: Full technical labor table with entity and date
```json
{
  "json": {   
   
    "project_number": "2025/085",
    "work_tasks": [
      {
        "work": "A",
        "manual_labor_hours": {
          "MOF": 1.0,
          "MOCQ": 0,
          "MOMA": 0,
          "MOM": 0,
          "MOT": 2.0
        }
      },
      {
        "work": "C",
        "manual_labor_hours": {
          "MOF": 0.5,
          "MOCQ": 0,
          "MOMA": 0,
          "MOM": 18.0,
          "MOT": 1.0
        }
      }
    ]   
  }
}
```

---

## VALIDATION

- **project_number**: Must be a string with a valid project identifier. If missing, return `null`.
- **work_tasks**: Must be an array of objects. Each object must contain the `work` and `manual_labor_hours` fields.
- **manual_labor_hours**: Each key (`MOF`, `MOCQ`, `MOMA`, `MOM`, `MOT`) must be present.Values are numbers/decimals. If a cell is blank, output `0.0`. If unreadable, output `null`.

- **language**: Must be one of `"pt-PT"`, `"en-GB"`, or `"en-US"` — if not detectable, return `"unknown"`.
- **All labor hour values** must be numbers (floats). Do not accept strings like `"1.5"` — convert to `1.5`.
- **No values should be copied** from previous rows or shifted — each row is independent.

> ✅ **Pass**: All fields meet validation rules.  
> ❌ **Fail**: Any field is missing, malformed, or violates extraction rules.

---
