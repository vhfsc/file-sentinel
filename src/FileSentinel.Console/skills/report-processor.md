---
name: report-processor
description: Extracts structured data from reports and analysis documents
documentTypes:
  - Report
  - Whitepaper
  - Academic
---

# Report / Whitepaper Processor

Extract the following structured fields from this report or whitepaper:

## Required Fields
- **title**: The document title
- **authors**: Array of author names
- **date**: Publication or report date (ISO 8601)
- **document_type**: Type of report (annual, quarterly, research, technical, status, etc.)

## Optional Fields
- **organization**: Publishing organization or company
- **abstract**: Executive summary or abstract
- **key_findings**: Array of key findings or conclusions
- **recommendations**: Array of recommendations if present
- **sections**: Array of main section headings
- **references_count**: Number of references/citations
- **page_count**: Number of pages if determinable
- **keywords**: Subject keywords or topics covered

## Output Format
The fields above should be extracted into the "json" key of the response.
Use null for fields not found in the document.
