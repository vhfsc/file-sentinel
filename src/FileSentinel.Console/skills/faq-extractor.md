---
name: faq-extractor
description: Extracts structured Q&A pairs from FAQ documents, questionnaires, and Q&A-formatted content
documentTypes:
  - FAQ
  - Manual
  - Questionnaire
---

# FAQ / Q&A Document Processor

Extract ALL question and answer pairs from this document.
The document is structured as a series of questions with their corresponding answers.
Questions may be in various formats: numbered, bulleted, labeled with Q:/Pergunta:, or formatted as table rows.

## CRITICAL INSTRUCTIONS
- Extract EVERY question-answer pair found in the document text
- Preserve the EXACT question text (do not paraphrase)
- Preserve the FULL answer text (do not truncate or summarize)
- The document may contain content in Portuguese or other languages — keep the original language
- Questions may span multiple lines
- Answers may span multiple paragraphs
- If a question has sub-questions, treat each sub-question as its own pair

## Required Fields
- **document_title**: The title or subject of the FAQ document
- **total_questions**: Total number of Q&A pairs extracted (integer)
- **qa_pairs**: Array of objects, each with:
  - **q**: The full question text
  - **a**: The full answer text
  - **page**: Page number where this Q&A appears (if identifiable from "--- Page N ---" markers)

## Optional Fields
- **category**: The topic or category of the FAQ (e.g., "HR", "IT", "Benefits")
- **language**: The primary language of the document (e.g., "pt", "en")
- **source_organization**: The organization that published this FAQ

## Output Format
The fields above should be extracted into the "json" key of the response.
The qa_pairs array is the PRIMARY output — ensure ALL pairs are captured.
