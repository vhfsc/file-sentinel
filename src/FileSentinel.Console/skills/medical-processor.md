---
name: medical-processor
description: Extracts structured data from medical and health documents
documentTypes:
  - Medical
---

# Medical Document Processor

Extract the following structured fields from this medical document:

## Required Fields
- **document_type**: Type (prescription, lab results, diagnosis, insurance claim, medical report, etc.)
- **patient_name**: Patient name if visible
- **date**: Document date (ISO 8601)

## Optional Fields
- **provider_name**: Healthcare provider or facility name
- **provider_type**: Doctor, hospital, clinic, lab, pharmacy, etc.
- **diagnosis**: Array of diagnoses or conditions mentioned
- **medications**: Array of medications with dosage and frequency
- **procedures**: Array of procedures performed
- **lab_results**: Array of test results with values and reference ranges
- **vital_signs**: Blood pressure, heart rate, etc. if present
- **follow_up**: Follow-up instructions or next appointment
- **insurance_info**: Insurance details if present
- **referrals**: Any specialist referrals

## Output Format
The fields above should be extracted into the "json" key of the response.
Use null for fields not found in the document.

## IMPORTANT
Handle medical information with care. Extract factually without interpretation.
