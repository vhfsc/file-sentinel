# File Sentinel — RAG Test Scenarios

**Date:** 2026-04-16  
**Status:** Planning  
**Purpose:** Executable test scenarios to validate RAG search quality, measure regressions, and benchmark improvements.  
**References:** [RAG-OPTIMIZATION-PLAN.md](RAG-OPTIMIZATION-PLAN.md), [RAG-SYSTEM.md](architecture/RAG-SYSTEM.md)

---

## Test Infrastructure Design

### Test Runner Architecture

Tests are designed as **integration tests** that run actual queries against the SQLite database and vector store with real embedded documents. They capture:

1. **Retrieved documents** — Which files were returned, in what order, with what scores
2. **Context sent to LLM** — The actual text passed as context (intercepted before LLM call)
3. **LLM answer** — The generated response (can use mock LLM for deterministic testing)
4. **Timing** — Retrieval latency, generation latency
5. **Ground truth comparison** — Expected answer vs actual answer

```csharp
public class RagSearchTestFixture : IAsyncLifetime
{
    public ApplicationDbContext Db { get; private set; } = null!;
    public SqliteVectorStore VectorStore { get; private set; } = null!;
    public RagQueryHandler QueryHandler { get; private set; } = null!;
    
    // Captured during test execution
    public string? CapturedContext { get; set; }
    public string? CapturedSystemPrompt { get; set; }
    public List<string> RetrievedFileNames { get; set; } = [];
    
    public async Task InitializeAsync()
    {
        // Use test database with pre-seeded documents
        // Wire up an LLM interceptor that captures the system prompt & context
    }
    
    public Task DisposeAsync() { ... }
}
```

### Test Data Seeding

Pre-seed the test database with known documents covering key scenarios:

| Document | Type | Key Fields | Purpose |
|----------|------|------------|---------|
| `EDP_20230626.pdf` | Bill | total=79.53€, electricity=48.25€, gas=16.95€ | Bill total regression test |
| `EDP_20230525.pdf` | Bill | total=65.00€, electricity=42.00€ | Bill comparison test |
| `Water_Bill_May2023.pdf` | Bill | total=35.50€, service=water | Cross-type bill search |
| `Invoice_TechCorp_001.pdf` | Invoice | total=1500€, vendor=TechCorp | Invoice vs Bill distinction |
| `Resume_JohnDoe.pdf` | Resume | name=John, skills=C#/Python | Non-financial document |
| `FAQ_ProductGuide.pdf` | FAQ | 15 Q&A pairs | FAQ chunking test |
| `Contract_Lease_2023.pdf` | Contract | term=12 months, rent=800€ | Contract section search |
| `Report_Annual_2023.pdf` | Report | revenue=50K, sections=5 | Multi-section search |

---

## Scenario Categories

### Category A: @file: Targeted Queries (Regression Tests)

These test the CRITICAL regression where `@file:` queries return incorrect answers.

#### A.1 — Bill Total (The EDP Problem)

```
Scenario: User asks for bill total via @file: directive
Query: "@file:EDP_20230626.pdf how much is the bill in total?"
Expected Answer Must Contain: "79.53"
Expected Answer Must NOT Contain: "44.04"
Expected Sources: ["EDP_20230626.pdf"]
Expected Query Type: Hybrid
Validation:
  - Context MUST include StructuredDataJson with total_amount: "79.53 €"
  - Context MUST include StructuredDataJson BEFORE FullExtraction
  - LLM should NOT recalculate from line items
Ground Truth: total_amount = "79.53 €"
```

#### A.2 — Bill Provider Name

```
Scenario: User asks who the bill is from
Query: "@file:EDP_20230626.pdf who is the provider?"
Expected Answer Must Contain: "EDP"
Expected Sources: ["EDP_20230626.pdf"]
Ground Truth: provider_name = "EDP Comercial"
```

#### A.3 — Bill Due Date

```
Scenario: User asks when bill is due
Query: "@file:EDP_20230626.pdf when is the due date?"
Expected Answer Must Contain: "2023-07-06" OR "6 jul" OR "July 6"
Expected Sources: ["EDP_20230626.pdf"]
Ground Truth: due_date = "2023-07-06"
```

#### A.4 — Bill Charges Breakdown

```
Scenario: User asks for detailed breakdown
Query: "@file:EDP_20230626.pdf give me a breakdown of all charges"
Expected Answer Must Contain: "48.25" AND "16.95" AND "14.33"
Expected Sources: ["EDP_20230626.pdf"]
Validation: Answer should list electricity, gas, and taxes separately
Ground Truth: electricity=48.25€, gas=16.95€, taxes=14.33€
```

#### A.5 — Bill Service Type

```
Scenario: User asks what type of bill it is
Query: "@file:EDP_20230626.pdf what type of service is this bill for?"
Expected Answer Must Contain: "electricity" OR "eletricidade"
Expected Sources: ["EDP_20230626.pdf"]
Ground Truth: service_type = "electricity"
```

#### A.6 — Bill Customer Info

```
Scenario: User asks about the customer
Query: "@file:EDP_20230626.pdf who is the customer?"
Expected Answer Must Contain: "MARIA HELENA FERREIRA TEIXEIRA"
Expected Sources: ["EDP_20230626.pdf"]
Ground Truth: customer_name = "MARIA HELENA FERREIRA TEIXEIRA"
```

---

### Category B: Semantic Search Queries (No @file: directive)

#### B.1 — Find Bills by Topic

```
Scenario: User searches for electricity bills without specifying a file
Query: "show me my electricity bills"
Expected Sources Should Include: Any file with service_type=electricity
Expected Query Type: Metadata or Hybrid
Validation:
  - Should find EDP bills via tag "electricity" or "eletricidade" or service_type
  - Should NOT return water bills or invoices
```

#### B.2 — Cross-Language Search (Portuguese)

```
Scenario: User queries in Portuguese for a document stored with English metadata
Query: "quanto paguei de eletricidade?"
Expected Sources Should Include: EDP bill files
Validation:
  - "eletricidade" should match documents tagged "electricity"
  - Internal search tags (Phase 3) should bridge the language gap
  - Pre-Phase 3: this may fail — baseline measurement
```

#### B.3 — Cross-Language Search (English for Portuguese Document)

```
Scenario: User queries in English for a Portuguese-language document
Query: "find my water utility bills"
Expected Sources Should Include: Any water bill regardless of source language
Validation:
  - "water" should match "água" in document content
  - Tags should normalize across languages
```

#### B.4 — Amount-Based Search

```
Scenario: User searches by amount
Query: "which bills are over 50 euros?"
Expected Sources Should Include: EDP (79.53€), Water (65.00€ if exists)
Expected Sources Should NOT Include: Bills under 50€
Validation:
  - Structured data amounts should be searchable
  - Phase 6 (denormalized amount field) enables this as SQL query
```

#### B.5 — Time-Based Search

```
Scenario: User searches for bills from a specific period
Query: "find bills from May 2023"
Expected Sources Should Include: Files with billing_period containing May 2023
Validation:
  - Should match billing_period field in structured data
  - Internal temporal tags ("may-2023", "q2-2023") should help
```

---

### Category C: Hybrid Queries (Multi-Source Reasoning)

#### C.1 — Total Across Multiple Bills

```
Scenario: User asks for sum across multiple documents
Query: "what is the total of all my utility bills?"
Expected Sources Should Include: ALL bill-type documents
Validation:
  - All Bill-type documents should be retrieved
  - Context should include structured data with total_amount for each
  - LLM should sum the amounts correctly
  - Show math: "79.53 + 65.00 + ... = X"
```

#### C.2 — Compare Two Documents

```
Scenario: User compares two bills
Query: "compare my EDP bills from May and June"
Expected Sources Should Include: Both EDP bill files
Expected Query Type: Semantic or Hybrid
Validation:
  - Both files found and included in context
  - Comparison highlights differences in amounts, consumption
```

#### C.3 — Invoice vs Bill Distinction

```
Scenario: User asks about invoices but database has bills
Query: "show me my invoices"
Expected Sources Should Include: Invoice-type documents
Expected Sources Should NOT Include: Bill-type documents
Validation:
  - Bill vs Invoice classification is respected in search
  - Tags correctly distinguish the types
```

---

### Category D: FAQ and Multi-Section Documents

#### D.1 — FAQ Specific Question

```
Scenario: User asks a question that matches a specific FAQ entry
Query: "how do I reset my password?"
Expected: The specific Q&A pair about password reset is retrieved
Validation:
  - With Phase 2 (QAPair chunks), the exact Q+A is a chunk
  - Without Phase 2, the correct page/section should still be found
  - Answer should quote the FAQ answer, not generic advice
```

#### D.2 — Report Section Search

```
Scenario: User asks about a specific section of a report
Query: "what were the Q3 revenue numbers?"
Expected: The section containing Q3 financials is retrieved
Validation:
  - Correct section/page is in the context
  - Answer contains actual numbers from the report
```

---

### Category E: Conversation Context (Multi-Turn)

#### E.1 — Follow-Up Without Re-Specifying File

```
Scenario: User asks about a file, then asks follow-up
Turn 1: "@file:EDP_20230626.pdf how much is the total?"
Turn 2: "what about the electricity portion specifically?"
Expected for Turn 2:
  - Should carry forward @file:EDP_20230626.pdf from Turn 1
  - Should answer: "48.25 €" (electricity charge)
  - Should NOT search broadly for unrelated documents
```

#### E.2 — Topic Shift Detection

```
Scenario: User changes topic mid-conversation
Turn 1: "@file:EDP_20230626.pdf how much is the total?"
Turn 2: "what about my resume?"
Expected for Turn 2:
  - Should NOT carry forward EDP file target
  - Should search for Resume-type documents
  - "resume" triggers broad search, not continuation
```

#### E.3 — Progressive Refinement

```
Scenario: User progressively narrows query
Turn 1: "show me my bills"
Turn 2: "only electricity ones"
Turn 3: "from 2023"
Expected for Turn 3:
  - Should combine context: electricity bills from 2023
  - Retrieval query should include: "electricity bills 2023"
```

---

### Category F: Edge Cases & Error Handling

#### F.1 — No Matching Documents

```
Scenario: User asks about something not in the database
Query: "show me my mortgage documents"
Expected: "No relevant documents found" or similar message
Validation: No fabricated information, graceful degradation
```

#### F.2 — Very Long Document

```
Scenario: User targets a 50+ page document
Query: "@file:LargeReport.pdf what are the conclusions?"
Expected: Conclusions section is found despite document size
Validation:
  - Chunk containing conclusions must be in context
  - Parent-child pattern should include surrounding context
```

#### F.3 — Multiple Files with Similar Names

```
Scenario: User targets a file that matches multiple stored files
Query: "@file:EDP how much?"
Expected: Should match multiple EDP files OR ask for clarification
Validation:
  - All matching files included in context
  - Answer addresses all matches or asks which one
```

#### F.4 — Special Characters in Query

```
Scenario: User query contains special characters
Query: "@file:T.%20Informática.docx what is this about?"
Expected: File should be found despite encoding
Validation: URL-encoded names, accented characters work
```

---

## Test Implementation

### Test Class Structure

```csharp
namespace FileSentinel.Tests;

/// <summary>
/// RAG search quality integration tests.
/// These tests verify that queries return the correct documents and context.
/// 
/// Test naming convention: {Category}_{Scenario}_{Expectation}
/// Example: A1_BillTotal_ReturnsCorrectAmount
/// </summary>
public class RagSearchQualityTests : IClassFixture<RagSearchTestFixture>
{
    private readonly RagSearchTestFixture _fixture;
    
    public RagSearchQualityTests(RagSearchTestFixture fixture) => _fixture = fixture;
    
    // --- Category A: @file: Targeted ---
    
    [Fact]
    public async Task A1_BillTotal_ReturnsCorrectAmount()
    {
        // Arrange
        var query = "@file:EDP_20230626.pdf how much is the bill in total?";
        
        // Act
        var result = await _fixture.QueryHandler.QueryAsync(query);
        
        // Assert — the answer MUST contain the correct total
        result.IsSuccess.Should().BeTrue();
        result.Value.Answer.Should().Contain("79.53");
        result.Value.Answer.Should().NotContain("44.04"); // The known wrong answer
        result.Value.SourceFiles.Should().Contain(f => f.Contains("EDP"));
        
        // Verify context quality
        _fixture.CapturedContext.Should().Contain("total_amount");
        _fixture.CapturedContext.Should().Contain("79.53");
    }
    
    [Fact]
    public async Task A1_BillTotal_StructuredDataAppearsBeforeFullExtraction()
    {
        var query = "@file:EDP_20230626.pdf how much is the bill in total?";
        await _fixture.QueryHandler.QueryAsync(query);
        
        var contextText = _fixture.CapturedContext!;
        var jsonPosition = contextText.IndexOf("Structured Data", StringComparison.OrdinalIgnoreCase);
        var fullTextPosition = contextText.IndexOf("Full Document Text", StringComparison.OrdinalIgnoreCase);
        
        // Structured data MUST appear before full extraction in context
        jsonPosition.Should().BeLessThan(fullTextPosition, 
            "Structured JSON should be presented before raw text to avoid LLM attention bias");
    }
    
    [Fact]
    public async Task A4_BillBreakdown_IncludesAllCharges()
    {
        var query = "@file:EDP_20230626.pdf give me a breakdown of all charges";
        var result = await _fixture.QueryHandler.QueryAsync(query);
        
        result.IsSuccess.Should().BeTrue();
        result.Value.Answer.Should().Contain("48.25");  // Electricity
        result.Value.Answer.Should().Contain("16.95");  // Gas
        result.Value.Answer.Should().Contain("14.33");  // Taxes
    }
    
    // --- Category B: Semantic Search ---
    
    [Fact]
    public async Task B1_FindBillsByTopic_ReturnsElectricityBills()
    {
        var query = "show me my electricity bills";
        var result = await _fixture.QueryHandler.QueryAsync(query);
        
        result.IsSuccess.Should().BeTrue();
        result.Value.SourceFiles.Should().Contain(f => f.Contains("EDP"));
    }
    
    [Fact]
    public async Task B2_CrossLanguagePortuguese_FindsElectricityBills()
    {
        var query = "quanto paguei de eletricidade?";
        var result = await _fixture.QueryHandler.QueryAsync(query);
        
        result.IsSuccess.Should().BeTrue();
        // Should find EDP bills despite query being in Portuguese
        result.Value.SourceFiles.Should().NotBeEmpty();
        result.Value.SourceFiles.Should().Contain(f => f.Contains("EDP") || f.Contains("electricity"));
    }
    
    // --- Category C: Hybrid ---
    
    [Fact]
    public async Task C1_TotalAcrossMultipleBills_SumsCorrectly()
    {
        var query = "what is the total of all my utility bills?";
        var result = await _fixture.QueryHandler.QueryAsync(query);
        
        result.IsSuccess.Should().BeTrue();
        // All bill documents should be in sources
        result.Value.SourceCount.Should().BeGreaterThanOrEqualTo(2);
    }
    
    // --- Category E: Conversation ---
    
    [Fact]
    public async Task E1_FollowUp_CarriesForwardFileTarget()
    {
        var history = new List<(string Role, string Text)>
        {
            ("user", "@file:EDP_20230626.pdf how much is the total?"),
            ("assistant", "The total bill is 79.53 €."),
            ("user", "what about the electricity portion specifically?")
        };
        
        var result = await _fixture.QueryHandler.QueryAsync(
            "what about the electricity portion specifically?", history);
        
        result.IsSuccess.Should().BeTrue();
        result.Value.Answer.Should().Contain("48");  // Electricity is ~48€
        result.Value.SourceFiles.Should().Contain(f => f.Contains("EDP"));
    }
    
    [Fact] 
    public async Task E2_TopicShift_DoesNotCarryForwardTarget()
    {
        var history = new List<(string Role, string Text)>
        {
            ("user", "@file:EDP_20230626.pdf how much is the total?"),
            ("assistant", "The total bill is 79.53 €."),
            ("user", "what about my resume?")
        };
        
        var result = await _fixture.QueryHandler.QueryAsync("what about my resume?", history);
        
        result.IsSuccess.Should().BeTrue();
        // Should NOT include EDP file
        result.Value.SourceFiles.Should().NotContain(f => f.Contains("EDP"));
    }
}
```

### Retrieval Quality Metrics Test

```csharp
/// <summary>
/// Tests that measure retrieval quality metrics.
/// Run these after RAG changes to detect regressions.
/// </summary>
public class RagRetrievalMetricsTests : IClassFixture<RagSearchTestFixture>
{
    private readonly RagSearchTestFixture _fixture;
    
    [Fact]
    public async Task RetrievalPrecisionAtK_ForBillQueries_IsAboveThreshold()
    {
        var testCases = new[]
        {
            ("how much is my electricity bill?", new[] { "EDP" }),
            ("show me water bills", new[] { "Water" }),
            ("find all utility bills", new[] { "EDP", "Water", "Gas" })
        };
        
        var totalRelevant = 0;
        var totalRetrieved = 0;
        
        foreach (var (query, expectedKeywords) in testCases)
        {
            var result = await _fixture.QueryHandler.QueryAsync(query);
            if (result.IsFailed) continue;
            
            totalRetrieved += result.Value.SourceFiles?.Count ?? 0;
            totalRelevant += result.Value.SourceFiles?
                .Count(f => expectedKeywords.Any(k => f.Contains(k, StringComparison.OrdinalIgnoreCase))) ?? 0;
        }
        
        var precision = totalRetrieved > 0 ? (double)totalRelevant / totalRetrieved : 0;
        precision.Should().BeGreaterThanOrEqualTo(0.7, 
            "At least 70% of retrieved documents should be relevant to the query");
    }
}
```

---

## Test Execution Plan

### Phase 1 Tests (Run Immediately After Phase 1 Changes)

| Test | Status | Pass Criteria |
|------|--------|--------------|
| A.1 Bill Total | **MUST PASS** | Answer contains "79.53" |
| A.2 Provider Name | MUST PASS | Answer contains "EDP" |
| A.3 Due Date | MUST PASS | Answer contains correct date |
| A.4 Charges Breakdown | MUST PASS | All 3 charge amounts present |
| A.5 Service Type | MUST PASS | "electricity" in answer |
| A.6 Customer Info | MUST PASS | Customer name in answer |
| Context ordering | MUST PASS | JSON before FullExtraction |

### Phase 2 Tests (After Parent-Child Implementation)

| Test | Status | Pass Criteria |
|------|--------|--------------|
| D.1 FAQ Question | SHOULD PASS | Correct Q&A pair in context |
| D.2 Report Section | SHOULD PASS | Correct section retrieved |
| F.2 Large Document | SHOULD PASS | Relevant chunks found |

### Phase 3 Tests (After Internal Tags)

| Test | Status | Pass Criteria |
|------|--------|--------------|
| B.2 Portuguese Search | SHOULD PASS | Cross-language match |
| B.3 English for PT Doc | SHOULD PASS | Cross-language match |
| B.5 Time-Based Search | SHOULD PASS | Temporal tag matching |

### Phase 4 Tests (After Query Preprocessing)

| Test | Status | Pass Criteria |
|------|--------|--------------|
| B.1 Find by Topic | SHOULD PASS | Intent-aware retrieval |
| B.4 Amount Search | SHOULD PASS | Numerical search |

### Baseline Tests (Run Before ANY Changes)

Run ALL tests as baseline to document current behavior. Mark which pass/fail:

```bash
# Run baseline, save results
dotnet test --logger "trx;LogFileName=rag-baseline-$(date +%Y%m%d).trx" \
    --filter "FullyQualifiedName~RagSearch"
```

---

## CLI Test Runner

For ad-hoc testing and tuning, add a CLI command to the `RagTestCli`:

```
fs-test rag --scenario A1          # Run specific scenario
fs-test rag --category A           # Run all @file: tests
fs-test rag --all                  # Run all scenarios
fs-test rag --baseline             # Save baseline results
fs-test rag --compare baseline     # Compare current vs baseline
fs-test rag --query "custom query" --expected "79.53"  # Ad-hoc test
```

This enables iterative tuning: change a parameter → run tests → see impact → iterate.

---

## Data Collection Template

For each test run, capture:

```json
{
  "timestamp": "2026-04-16T10:30:00Z",
  "scenario": "A1_BillTotal",
  "query": "@file:EDP_20230626.pdf how much is the bill in total?",
  "queryType": "Hybrid",
  "retrievalTimeMs": 245,
  "generationTimeMs": 1830,
  "sourceCount": 1,
  "sourceFiles": ["20260415-222659_EDP_20230626.pdf"],
  "contextChars": 18450,
  "contextStructuredDataPosition": 150,
  "contextFullExtractionPosition": 2100,
  "answer": "The total bill is 79.53 €",
  "expectedContains": ["79.53"],
  "expectedNotContains": ["44.04"],
  "passed": true,
  "notes": "Phase 1.1 fix - structured data now appears first"
}
```
