---
name: contract-processor
description: Extracts structured data from contracts and legal agreements
documentTypes:
  - Contract
  - Legal
---

# Contract / Legal Document Processor

Extract the following structured fields from this contract or legal document:

## Required Fields
- **title**: The document/agreement title
- **parties**: Array of parties involved (names and roles)
- **effective_date**: When the agreement takes effect (ISO 8601)
- **document_type**: Type (employment, lease, NDA, service, purchase, etc.)

## Optional Fields
- **expiration_date**: End date or term expiration
- **renewal_terms**: Auto-renewal or renewal conditions
- **payment_terms**: Payment amounts, schedules, or conditions
- **total_value**: Total contract value if specified
- **key_obligations**: Array of main obligations for each party
- **termination_clause**: Summary of termination conditions
- **governing_law**: Jurisdiction or governing law
- **signatures**: Array of signatories with names and dates
- **confidentiality**: Whether NDA/confidentiality clauses exist
- **penalties**: Any penalty or liability clauses

## Output Format
The fields above should be extracted into the "json" key of the response.
Use null for fields not found in the document.
