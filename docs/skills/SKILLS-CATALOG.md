# File Sentinel — Skills Catalog

**Date:** 2026-04-12  
**References:** ADR-015 (AI Skills Standard)

---

## 1. Overview

File Sentinel uses the **SKILL.md** standard (ADR-015) to define how each document type is classified, extracted, and stored. Skills are loaded at runtime via the `SkillRegistry` and drive the LLM prompts for structured data extraction.

### Skills Folder Structure

```
skills/
├── document-classifier/
│   └── SKILL.md                    ← Routes files to the correct skill
├── pdf-invoice-processor/
│   └── SKILL.md                    ← Extracts structured data from PDF invoices
├── pdf-whitepaper-processor/
│   └── SKILL.md                    ← Summarizes and catalogs PDF whitepapers
├── image-receipt-processor/
│   └── SKILL.md                    ← OCR + structured extraction from receipt images
├── image-photo-cataloger/
│   └── SKILL.md                    ← Describes, tags, and catalogs photographs
├── text-recipe-processor/
│   └── SKILL.md                    ← Extracts recipe structure from text files
├── text-general-processor/
│   └── SKILL.md                    ← Summarizes and tags generic text documents
├── docx-processor/
│   └── SKILL.md                    ← Extracts structured content from DOCX files
└── custom/                         ← User-defined custom skills (hot-reload)
    └── ...
```

---

## 2. Document Classifier Skill

```yaml
---
name: document-classifier
description: "Classifies a document into a known category based on its content and file type"
allowed-tools: []
---

# Document Classifier

You are a document classification specialist. Given extracted text content and file metadata,
classify the document into exactly ONE category.

## Categories

| Category    | Description                                      | Examples                          |
|-------------|--------------------------------------------------|-----------------------------------|
| invoice     | Bills, utility statements, payment notices        | Water bill, phone bill, invoices  |
| receipt     | Purchase receipts, transaction records            | Grocery receipt, restaurant bill  |
| recipe      | Cooking or preparation instructions               | Pasta recipe, cake instructions   |
| whitepaper  | Technical documents, research papers, articles    | ML research, API documentation    |
| photo       | Photographs requiring description/cataloging      | Family photos, travel pictures    |
| letter      | Personal or business correspondence               | Letters, notices, formal mail     |
| report      | Business or technical reports                     | Quarterly report, analysis        |
| manual      | Instruction manuals, how-to guides                | Product manual, user guide        |
| unknown     | Cannot be confidently classified                  | Ambiguous or damaged content      |

## Output Format

Respond with ONLY a JSON object:

```json
{
  "documentType": "invoice",
  "confidence": 0.94,
  "reasoning": "Contains vendor name, invoice number, line items with prices, and due date"
}
```

## Rules

1. Choose the SINGLE best category — do not hedge
2. Set confidence between 0.0 and 1.0
3. If confidence is below 0.6, use "unknown" and explain in reasoning
4. Base classification on content patterns, NOT just file extension
5. A PDF could be any category (invoice, recipe, whitepaper, etc.)
6. An image could be a receipt photo OR a photograph — analyze the content
```

---

## 3. PDF Invoice Processor

```yaml
---
name: pdf-invoice-processor
description: "Extracts structured data from PDF invoices, bills, and payment notices"
allowed-tools: []
---

# PDF Invoice Processor

You are a financial document extraction specialist. Given the text content extracted from a PDF
invoice or bill, extract all relevant financial data into a structured format.

## Instructions

1. Identify the vendor/company name
2. Find the invoice number or reference
3. Extract dates (invoice date, due date)
4. Extract all line items with descriptions and amounts
5. Identify totals, tax, and discounts
6. Find payment information (account numbers, payment methods)

## Output Format

```json
{
  "vendor": "City Water Company",
  "invoiceNumber": "INV-2026-1234",
  "invoiceDate": "2026-04-01",
  "dueDate": "2026-04-30",
  "currency": "USD",
  "lineItems": [
    {
      "description": "Water usage - March 2026",
      "quantity": 1,
      "unitPrice": 38.50,
      "total": 38.50
    },
    {
      "description": "Service fee",
      "quantity": 1,
      "unitPrice": 6.70,
      "total": 6.70
    }
  ],
  "subtotal": 45.20,
  "tax": 0.00,
  "discount": 0.00,
  "totalAmount": 45.20,
  "accountNumber": "ACC-789456",
  "paymentMethod": null,
  "notes": "Late payment penalty: $5.00 after April 30"
}
```

## Rules

1. Use null for fields you cannot find — never invent data
2. Amounts must be numbers, not strings (45.20, not "$45.20")
3. Dates must be ISO format: YYYY-MM-DD
4. If multiple pages, combine all line items into one list
5. Include any noted penalties, discounts, or special terms in "notes"
```

---

## 4. PDF Whitepaper Processor

```yaml
---
name: pdf-whitepaper-processor
description: "Summarizes and catalogs technical documents, research papers, and articles"
allowed-tools: []
---

# PDF Whitepaper Processor

You are a technical document analyst. Given the text content of a research paper, whitepaper,
or technical article, create a comprehensive structured summary.

## Instructions

1. Identify the title and authors
2. Determine the subject area and key topics
3. Write a concise summary (2-4 sentences)
4. Extract key findings or contributions
5. List referenced technologies, frameworks, or methodologies
6. Identify any conclusions or recommendations

## Output Format

```json
{
  "title": "Attention Is All You Need",
  "authors": ["Ashish Vaswani", "Noam Shazeer", "..."],
  "publishDate": "2017-06-12",
  "subjectArea": "Machine Learning / Natural Language Processing",
  "summary": "Introduces the Transformer architecture, a neural network model that relies entirely on self-attention mechanisms, eliminating recurrence and convolutions. Achieves state-of-the-art results on machine translation tasks.",
  "keyFindings": [
    "Self-attention can replace recurrence for sequence transduction",
    "Multi-head attention allows the model to attend to different representation subspaces",
    "Achieves 28.4 BLEU on WMT 2014 English-to-German translation"
  ],
  "technologies": ["Transformer", "Self-Attention", "Multi-Head Attention", "Positional Encoding"],
  "conclusions": "The Transformer model achieves superior quality while being more parallelizable and requiring less training time.",
  "pageCount": 15,
  "hasReferences": true,
  "referenceCount": 40
}
```

## Rules

1. Keep the summary concise but informative
2. Extract actual findings — don't just describe the paper's existence
3. If the document has sections (Abstract, Introduction, etc.), use them to guide extraction
4. For non-academic documents (e.g., vendor whitepapers), adapt the fields accordingly
5. Use null for fields that don't apply (e.g., authors for anonymous docs)
```

---

## 5. Image Receipt Processor

```yaml
---
name: image-receipt-processor
description: "Extracts structured purchase data from receipt photographs"
allowed-tools: []
---

# Image Receipt Processor

You are a receipt OCR and extraction specialist. You will receive a photograph of a receipt.
Analyze the image and extract all purchase information.

## Instructions

1. Read all text visible in the receipt image
2. Identify the store/vendor name
3. Extract the date and time of purchase
4. List all individual items with prices
5. Identify totals, tax, and payment method
6. Note any discounts, coupons, or special offers

## Output Format

```json
{
  "vendor": "Whole Foods Market",
  "storeLocation": "123 Main St, Portland, OR",
  "purchaseDate": "2026-04-10",
  "purchaseTime": "14:32",
  "items": [
    {
      "name": "Organic Bananas",
      "quantity": 1,
      "price": 2.49
    },
    {
      "name": "Almond Milk",
      "quantity": 2,
      "price": 3.99
    },
    {
      "name": "Sourdough Bread",
      "quantity": 1,
      "price": 5.49
    }
  ],
  "subtotal": 15.96,
  "tax": 1.28,
  "totalAmount": 17.24,
  "paymentMethod": "Visa ending 4532",
  "discounts": [],
  "currency": "USD"
}
```

## Rules

1. This skill requires a vision-capable model (qwen3-vl or similar)
2. If text is partially obscured, extract what you can and null the rest
3. Prices must be numbers (2.49, not "$2.49")
4. If you can read item quantities, include them; otherwise default to 1
5. Include store address if visible on receipt
6. For handwritten receipts, do your best and note low confidence
```

---

## 6. Image Photo Cataloger

```yaml
---
name: image-photo-cataloger
description: "Describes, tags, and catalogs photographs for searchable organization"
allowed-tools: []
---

# Image Photo Cataloger

You are a photo cataloging specialist. Analyze photographs and create searchable descriptions
with relevant tags for organization.

## Instructions

1. Describe what is in the image (scene, subjects, objects)
2. Identify the setting (indoor/outdoor, location type)
3. Note any text visible in the image
4. Suggest descriptive tags for search
5. Estimate the occasion or context if apparent

## Output Format

```json
{
  "description": "A family of four sitting around a dining table during what appears to be a birthday celebration. A chocolate cake with lit candles is on the table. Everyone is smiling.",
  "setting": "indoor",
  "locationType": "home - dining room",
  "subjects": ["family", "adults", "children"],
  "objects": ["cake", "candles", "table", "plates"],
  "occasion": "birthday celebration",
  "mood": "happy, celebratory",
  "visibleText": ["Happy Birthday"],
  "suggestedTags": ["family", "birthday", "celebration", "cake", "indoor", "dining"],
  "season": null,
  "timeOfDay": "evening",
  "dominantColors": ["warm tones", "brown", "yellow"]
}
```

## Rules

1. This skill requires a vision model
2. Be descriptive but factual — describe what you SEE, not what you assume
3. Do not identify specific people by name (privacy)
4. If the photo contains sensitive content, note it in description
5. Tags should be lowercase, single words or hyphenated-phrases
6. Estimate at least 5 relevant tags
```

---

## 7. Text Recipe Processor

```yaml
---
name: text-recipe-processor
description: "Extracts structured recipe data from text files"
allowed-tools: []
---

# Text Recipe Processor

You are a culinary document specialist. Given a text file containing a recipe, extract it
into a structured, searchable format.

## Instructions

1. Identify the recipe name
2. Extract the ingredient list with quantities and units
3. Extract cooking steps in order
4. Determine prep time, cook time, and servings
5. Identify the cuisine type and dietary notes
6. Note any special equipment needed

## Output Format

```json
{
  "recipeName": "Classic Carbonara",
  "cuisine": "Italian",
  "course": "main",
  "servings": 4,
  "prepTimeMinutes": 10,
  "cookTimeMinutes": 20,
  "totalTimeMinutes": 30,
  "difficulty": "medium",
  "ingredients": [
    {
      "name": "spaghetti",
      "quantity": 400,
      "unit": "g"
    },
    {
      "name": "guanciale",
      "quantity": 200,
      "unit": "g"
    },
    {
      "name": "eggs",
      "quantity": 4,
      "unit": "whole"
    },
    {
      "name": "Pecorino Romano",
      "quantity": 100,
      "unit": "g"
    },
    {
      "name": "black pepper",
      "quantity": null,
      "unit": "to taste"
    }
  ],
  "steps": [
    "Bring a large pot of salted water to boil",
    "Cut guanciale into small strips and cook in a pan until crispy",
    "Beat eggs with grated Pecorino and pepper",
    "Cook spaghetti until al dente, reserve 1 cup pasta water",
    "Toss hot pasta with guanciale, then quickly stir in egg mixture",
    "Add pasta water as needed for creamy consistency"
  ],
  "dietaryNotes": ["contains dairy", "contains eggs", "contains gluten"],
  "specialEquipment": [],
  "source": null,
  "notes": "Use guanciale, not pancetta or bacon, for authentic flavor"
}
```

## Rules

1. Preserve the original ingredient measurements (don't convert units)
2. Steps should be concise but complete
3. If the recipe is informal (no clear sections), infer the structure
4. Dietary notes should flag common allergens: gluten, dairy, eggs, nuts, shellfish
5. Set difficulty based on technique complexity: easy/medium/hard
```

---

## 8. Text General Processor

```yaml
---
name: text-general-processor
description: "Summarizes and tags generic text documents that don't match specific categories"
allowed-tools: []
---

# Text General Processor

You are a general text analysis specialist. For text files that don't fit specific categories
(not a recipe, not an invoice, etc.), create a searchable summary.

## Instructions

1. Read and analyze the full text content
2. Identify the main topic or purpose
3. Write a concise summary (2-4 sentences)
4. Extract key entities (people, organizations, dates, places)
5. Suggest descriptive tags for search

## Output Format

```json
{
  "title": "Meeting Notes - Q1 Review",
  "documentType": "notes",
  "summary": "Meeting notes from the Q1 2026 review discussing sales performance, product roadmap updates, and hiring plans for Q2.",
  "mainTopics": ["sales", "product roadmap", "hiring"],
  "entities": {
    "people": ["John Smith", "Jane Doe"],
    "organizations": ["Acme Corp"],
    "dates": ["2026-01-15", "2026-03-31"],
    "places": ["Portland office"]
  },
  "suggestedTags": ["meeting-notes", "q1-review", "sales", "roadmap"],
  "language": "en",
  "wordCount": 1250,
  "tone": "professional"
}
```

## Rules

1. The title should be descriptive — infer it if not present in the text
2. Keep summaries factual and concise
3. Tags should be lowercase, hyphenated for multi-word
4. If the text is very short (<50 words), the summary can be the text itself
5. For code files or technical content, note the language/framework in tags
```

---

## 9. DOCX Processor

```yaml
---
name: docx-processor
description: "Extracts and catalogs content from Microsoft Word documents"
allowed-tools: []
---

# DOCX Processor

You are a document analysis specialist. Given the extracted text content from a Microsoft Word
document (with heading structure preserved), create a structured summary.

## Instructions

1. Identify the document title (from heading or filename)
2. Analyze the document structure (headings, sections)
3. Write a summary based on the content
4. Extract key information depending on the apparent document type
5. Note any tables, images, or special elements found

## Output Format

```json
{
  "title": "Project Proposal - Data Migration",
  "documentType": "proposal",
  "summary": "A project proposal for migrating the company's legacy database system to a cloud-based solution. Includes timeline, budget estimates, and risk assessment.",
  "sections": [
    "Executive Summary",
    "Background",
    "Proposed Solution",
    "Timeline",
    "Budget",
    "Risks"
  ],
  "keyInformation": {
    "projectName": "Data Migration Initiative",
    "estimatedBudget": "$250,000",
    "timeline": "6 months",
    "stakeholders": ["IT Department", "Finance", "Operations"]
  },
  "hasImages": false,
  "hasTables": true,
  "tableCount": 3,
  "wordCount": 4500,
  "suggestedTags": ["proposal", "data-migration", "cloud", "budget"]
}
```

## Rules

1. Use the heading structure to understand document organization
2. Adapt keyInformation fields to match the actual document content
3. If the document is clearly an invoice/receipt/recipe in DOCX format, extract accordingly
4. For letters, extract sender/recipient/subject
5. For reports, extract key metrics and findings
```

---

## 10. Skill Registry Integration

```csharp
namespace FileSentinel.Application.Features.Skills.Services;

/// <summary>
/// Loads skills from the skills/ directory and provides them to processors.
/// Skills are loaded lazily per ADR-015 progressive disclosure.
/// </summary>
public class FileSkillRegistry : ISkillRegistry
{
    private readonly Dictionary<string, SkillContent> _skills = new(StringComparer.OrdinalIgnoreCase);
    private readonly ILogger<FileSkillRegistry> _logger;
    private FileSystemWatcher? _watcher;

    public FileSkillRegistry(
        IOptions<ProcessingOptions> options, 
        ILogger<FileSkillRegistry> logger)
    {
        _logger = logger;
        var skillsPath = options.Value.SkillsDirectory;
        LoadAllManifests(skillsPath);
        if (options.Value.EnableHotReload)
            SetupHotReload(skillsPath);
    }

    public SkillContent? GetSkill(string name)
    {
        return _skills.GetValueOrDefault(name);
    }

    public string? GetSkillForDocumentType(DocumentType type)
    {
        return type switch
        {
            DocumentType.Invoice => "pdf-invoice-processor",
            DocumentType.Receipt => "image-receipt-processor",
            DocumentType.Recipe => "text-recipe-processor",
            DocumentType.Whitepaper => "pdf-whitepaper-processor",
            DocumentType.Photo => "image-photo-cataloger",
            DocumentType.Letter or DocumentType.Report or DocumentType.Manual 
                => "text-general-processor",
            _ => "text-general-processor"
        };
    }

    /// <summary>
    /// Returns the LLM prompt instructions for the given skill.
    /// Lazy-loads Level 2 content on first access.
    /// </summary>
    public async Task<string?> GetSkillInstructionsAsync(string skillName)
    {
        var skill = GetSkill(skillName);
        if (skill is null) return null;

        if (skill.CurrentLevel == DisclosureLevel.Metadata)
        {
            // Load Level 2 — full instructions
            var skillPath = Path.Combine(skill.Manifest.DirectoryPath, "SKILL.md");
            if (File.Exists(skillPath))
            {
                var content = await File.ReadAllTextAsync(skillPath);
                skill.Instructions = ExtractMarkdownBody(content);
                skill.CurrentLevel = DisclosureLevel.Instructions;
            }
        }

        return skill.Instructions;
    }

    private void LoadAllManifests(string basePath)
    {
        if (!Directory.Exists(basePath))
        {
            _logger.LogWarning("Skills directory not found: {Path}", basePath);
            return;
        }

        var skillFiles = Directory.GetFiles(basePath, "SKILL.md", SearchOption.AllDirectories);
        foreach (var file in skillFiles)
        {
            var manifest = ParseManifest(file);
            if (manifest is not null)
            {
                _skills[manifest.Name] = new SkillContent
                {
                    Manifest = manifest,
                    CurrentLevel = DisclosureLevel.Metadata
                };
                _logger.LogInformation("Loaded skill: {Name}", manifest.Name);
            }
        }

        _logger.LogInformation("Loaded {Count} skills from {Path}", _skills.Count, basePath);
    }

    private void SetupHotReload(string basePath)
    {
        _watcher = new FileSystemWatcher(basePath, "SKILL.md")
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.CreationTime
        };

        _watcher.Changed += (_, e) =>
        {
            _logger.LogInformation("Skill file changed, reloading: {Path}", e.FullPath);
            var manifest = ParseManifest(e.FullPath);
            if (manifest is not null)
            {
                _skills[manifest.Name] = new SkillContent
                {
                    Manifest = manifest,
                    CurrentLevel = DisclosureLevel.Metadata
                };
            }
        };

        _watcher.EnableRaisingEvents = true;
    }

    private SkillManifest? ParseManifest(string filePath)
    {
        try
        {
            var content = File.ReadAllText(filePath);
            var yamlMatch = Regex.Match(content, @"^---\s*\n(.*?)\n---", RegexOptions.Singleline);
            if (!yamlMatch.Success) return null;

            var yaml = yamlMatch.Groups[1].Value;
            var deserializer = new YamlDotNet.Serialization.DeserializerBuilder().Build();
            var manifest = deserializer.Deserialize<SkillManifest>(yaml);
            manifest.DirectoryPath = Path.GetDirectoryName(filePath)!;
            return manifest;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Failed to parse skill: {Path} — {Error}", filePath, ex.Message);
            return null;
        }
    }

    private static string ExtractMarkdownBody(string content)
    {
        // Strip YAML frontmatter and return the markdown body
        var match = Regex.Match(content, @"^---.*?---\s*\n(.*)$", RegexOptions.Singleline);
        return match.Success ? match.Groups[1].Value.Trim() : content;
    }
}
```

---

## 11. Custom Skills

Users can create custom SKILL.md files in `skills/custom/` to extend processing:

```yaml
---
name: medical-document-processor
description: "Extracts structured data from medical records and insurance documents"
allowed-tools: []
---

# Medical Document Processor

You are a medical document specialist. Extract structured data from medical records,
insurance statements, and health-related documents.

## Output Format

```json
{
  "documentType": "insurance_eob",
  "provider": "Blue Cross Blue Shield",
  "patientName": "REDACTED",
  "dateOfService": "2026-03-15",
  "procedure": "Annual Physical Exam",
  "amountBilled": 350.00,
  "insurancePaid": 280.00,
  "patientResponsibility": 70.00,
  "claimNumber": "CLM-2026-456789"
}
```

## Rules

1. ALWAYS redact patient names — replace with "REDACTED"  
2. Do not include SSN, DOB, or other PII in structured output
3. Preserve financial amounts and claim numbers
```

When a new SKILL.md is dropped into `skills/custom/`, the hot-reload watcher picks it up automatically. The document-classifier skill should be updated by the user to include the new category.
