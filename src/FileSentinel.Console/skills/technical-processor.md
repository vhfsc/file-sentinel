---
name: technical-processor
description: Extracts structured data from technical documents, code files, and specifications
documentTypes:
  - Technical
---

# Technical Document Processor

Extract the following structured fields from this technical document:

## Required Fields
- **title**: Document or project title
- **document_type**: Type (specification, architecture, API docs, code, README, config, etc.)
- **technology_stack**: Array of technologies, languages, or frameworks mentioned

## Optional Fields
- **version**: Document or software version
- **authors**: Array of authors or contributors
- **purpose**: Brief purpose or description
- **dependencies**: Array of external dependencies mentioned
- **apis**: Array of API endpoints or interfaces described
- **data_models**: Array of data models or schemas defined
- **architecture_patterns**: Design patterns mentioned (MVC, microservices, etc.)
- **programming_languages**: Array of programming languages used or mentioned
- **deployment_info**: Deployment details (cloud, on-premise, containers, etc.)
- **license**: Software license type if mentioned

## Output Format
The fields above should be extracted into the "json" key of the response.
Use null for fields not found in the document.
