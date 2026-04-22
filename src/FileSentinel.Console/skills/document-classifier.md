---
name: document-classifier
description: General document classifier - provides classification guidance to the pipeline
---

# Document Classifier

Analyze this document and classify it into one of these categories:

- **Bill**: Utility bills, recurring service charges (electricity, water, gas, internet, phone, TV, insurance, condominium)
- **Invoice**: Commercial invoices, purchase orders, one-time service invoices (NOT utility bills)
- **Receipt**: Purchase receipts, transaction confirmations
- **Recipe**: Cooking recipes, food preparation instructions
- **Whitepaper**: Technical papers, research documents, academic papers
- **Photo**: Photographs, screenshots (no document structure)
- **Letter**: Personal or business correspondence
- **Report**: Business reports, analytics, summaries
- **Manual**: User manuals, guides, how-to documents

## Key Distinction
- "Bill" = Recurring utility/service charges from providers (electricity, water, gas, internet, phone, TV)
- "Invoice" = Commercial purchases or one-time services (product orders, consulting, freelancing)
- If the document has account numbers, billing periods, consumption/usage data → it's a **Bill**
- If the document has line items, quantities, order numbers → it's an **Invoice**

## Instructions
1. Read the content carefully
2. Look for structural indicators (headers, tables, specific terminology)
3. Consider the filename if available
4. Assign the most likely category
5. Provide a confidence score (0.0 to 1.0)

## Output
Return JSON: {"type": "Bill", "confidence": 0.95, "reasoning": "Contains utility provider info, account number, billing period, consumption data"}
