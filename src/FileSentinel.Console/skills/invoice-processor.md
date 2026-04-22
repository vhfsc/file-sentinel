---
name: invoice-processor
description: Extracts structured data from commercial invoices, purchase receipts, and service invoices (NOT utility bills)
documentTypes:
  - Invoice
  - Receipt
---

# Invoice / Receipt Processor

Extract the following structured fields from this invoice or receipt.
Note: This skill is for commercial invoices (purchases, services rendered, subscriptions).
Utility bills (electricity, water, gas, telecom) should use the Bill type, NOT Invoice.

## Required Fields
- **vendor_name**: The company or person issuing the invoice
- **invoice_number**: Invoice/receipt number or ID
- **date**: The date of the invoice (ISO 8601 format)
- **total_amount**: The total amount with currency (e.g., "€123.45" or "$99.99")
- **currency**: The currency code (EUR, USD, GBP, etc.)

## Optional Fields
- **due_date**: Payment due date if visible
- **tax_amount**: VAT/tax amount if listed separately 
- **line_items**: Array of items with description, quantity, unit_price, total
- **payment_method**: How payment was made if visible
- **seller_address**: Seller's address
- **buyer_name**: The buyer/customer name
- **buyer_address**: Buyer's address
- **seller_nif_tax_id**: Tax ID / NIF of the seller
- **buyer_nif_tax_id**: Tax ID / NIF of the buyer

## Output Format
The fields above should be extracted into the "json" key of the response.
Use null for fields not found in the document.
