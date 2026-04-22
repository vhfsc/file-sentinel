---
name: bill-processor
description: Extracts structured data from utility bills, service charges, and utility invoices
documentTypes:
  - Bill
---

# Bill / Utility Bill Processor

Extract the following structured fields from this bill or utility charge.
Note: Utility invoices (electricity, water, gas, telecom) should be classified as "Bill", not "Invoice".
Invoices are for commercial purchases or services rendered. Bills are for recurring utility/service charges.

## Required Fields
- **provider_name**: The utility company or service provider name
- **account_number**: Customer account number
- **billing_period**: The billing period (e.g., "2024-03-01 to 2024-03-31")
- **total_amount**: The total amount due with currency
- **due_date**: Payment due date (ISO 8601)
- **service_type**: Type of utility or service. Must be one of: electricity, water, gas, internet, phone, tv, insurance, condominium, other

## Optional Fields
- **previous_balance**: Previous balance amount
- **payments_received**: Payments made since last bill
- **current_charges**: Current period charges breakdown
- **usage_amount**: Usage quantity (e.g., "1500 gallons", "350 kWh")
- **usage_rate**: Price per unit
- **taxes_fees**: Tax and fee amounts
- **late_fee**: Late payment fee if applicable
- **service_address**: Address where service is provided
- **meter_readings**: Start and end meter readings if available
- **entity_nif_tax_id**: Tax ID / NIF of the provider
- **customer_name**: Name of the customer
- **customer_nif_tax_id**: Tax ID / NIF of the customer

## Organization Hints
- organize_by: service_type
- Sub-folder by service_type (e.g., bills/electricity/, bills/water/, bills/gas/)

## Output Format
The fields above should be extracted into the "json" key of the response.
Use null for fields not found in the document.
