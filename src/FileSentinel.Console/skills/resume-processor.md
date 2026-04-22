---
name: resume-processor
description: Extracts structured data from resumes and CVs
documentTypes:
  - Resume
---

# Resume / CV Processor

Extract the following structured fields from this resume or CV:

## Required Fields
- **full_name**: The candidate's full name
- **email**: Email address
- **phone**: Phone number
- **current_title**: Current or most recent job title

## Optional Fields
- **location**: City, state/country
- **linkedin**: LinkedIn profile URL
- **website**: Personal website or portfolio URL
- **summary**: Professional summary or objective statement
- **skills**: Array of skills mentioned
- **experience**: Array of work experience entries with:
  - company, title, start_date, end_date, description
- **education**: Array of education entries with:
  - institution, degree, field, graduation_date
- **certifications**: Array of certifications
- **languages**: Array of languages spoken
- **years_of_experience**: Total years of professional experience (estimated)

## Output Format
The fields above should be extracted into the "json" key of the response.
Use null for fields not found in the document.
