---
name: recipe-extractor
description: Extracts structured data from recipes
documentTypes:
  - Recipe
---

# Recipe Extractor

Extract structured recipe data from this document.

## Required Fields
- **title**: Name of the recipe
- **servings**: Number of servings
- **prep_time**: Preparation time
- **cook_time**: Cooking time
- **ingredients**: Array of {"item": "flour", "amount": "2", "unit": "cups"}
- **steps**: Array of instruction steps in order

## Optional Fields
- **cuisine**: Type of cuisine (Italian, Mexican, etc.)
- **difficulty**: Easy, Medium, Hard
- **calories**: Calorie count per serving if mentioned
- **source**: Original source/author
- **notes**: Any additional notes or tips

## Output
The fields above should be extracted into the "json" key of the response.
