---
name: financial-processor
description: Extracts structured data from financial documents
documentTypes:
  - Financial
---

# Financial Document Processor

Extract the following structured fields from this financial document:

## Required Fields
- **document_type**: Type (bank statement, tax form, investment report, budget, payslip, etc.)
- **institution**: Financial institution or issuing organization
- **period**: Statement period or tax year
- **date**: Document date (ISO 8601)

## Optional Fields
- **account_number**: Account number (last 4 digits only for security)
- **account_holder**: Name of account holder
- **opening_balance**: Starting balance
- **closing_balance**: Ending balance
- **total_credits**: Total deposits or credits
- **total_debits**: Total withdrawals or debits
- **transactions**: Array of significant transactions with date, description, amount
- **tax_info**: Tax-related amounts (income, deductions, refund, etc.)
- **interest_earned**: Interest earned
- **fees_charged**: Total fees
- **currency**: Currency code

## Output Format
The fields above should be extracted into the "json" key of the response.
Use null for fields not found in the document.
